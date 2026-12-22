package main

import (
	"encoding/json"
	"fmt"
	"image"
	"math/rand"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

// randSrc 是 agent 内独立的随机数源，供并发的自定义动作/识别回调安全使用。
var randSrc = rand.New(rand.NewSource(time.Now().UnixNano()))

// ── 日志落盘 ─────────────────────────────────────────────────────────────
//
// 2026-12-04：`--run-queue` 下 agent 子进程的 stdout 并没有可靠地合并进 run.log
// （实测 0 行 [Agent]），排查「为什么选了海坊主」「第 N 位替换后达成率」只能靠猜。
// 所以自己写文件：默认 `<agent.exe 所在目录>/../debug/agent.log`，
// 可用环境变量 MAAYYS_AGENT_LOG 指定绝对路径。
var (
	logMu   sync.Mutex
	logFile *os.File
	logInit bool
)

func openAgentLog() *os.File {
	if logInit {
		return logFile
	}
	logInit = true
	path := os.Getenv("MAAYYS_AGENT_LOG")
	if path == "" {
		exe, err := os.Executable()
		if err != nil {
			return nil
		}
		path = filepath.Join(filepath.Dir(exe), "..", "debug", "agent.log")
	}
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return nil
	}
	f, err := os.OpenFile(path, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o644)
	if err != nil {
		return nil
	}
	logFile = f
	return f
}

func logf(format string, a ...any) {
	msg := fmt.Sprintf(format, a...)
	// 先给父进程 stdout（界面日志面板仍能看到），失败也不影响落盘
	fmt.Printf("[agent] %s\n", msg)

	logMu.Lock()
	defer logMu.Unlock()
	f := openAgentLog()
	if f == nil {
		return
	}
	_, _ = fmt.Fprintf(f, "%s [agent] %s\n", time.Now().Format("15:04:05.000"), msg)
	_ = f.Sync()
}

// paramErr 记录参数解析失败并返回 false（自定义动作失败 → 走节点 on_error）。
func paramErr(name string, err error) bool {
	logf("ACTION %s: param error: %v", name, err)
	return false
}

// randRangeInt 返回 [min, max] 闭区间内的随机整数，min>max 时返回 min。
func randRangeInt(min, max int) int {
	if max <= min {
		return min
	}
	return min + randSrc.Intn(max-min+1)
}

// weightedPick 按权重随机选一个 key。所有权重 <=0 时返回 false。
func weightedPick(m map[string]int) (string, bool) {
	total := 0
	for _, w := range m {
		total += w
	}
	if total <= 0 {
		return "", false
	}
	r := randSrc.Intn(total)
	for k, w := range m {
		r -= w
		if r < 0 {
			return k, true
		}
	}
	// 理论不可达，map 遍历兜底
	for k := range m {
		return k, true
	}
	return "", false
}

// ── 截图坐标 ≠ 客户区坐标，但**不要自己换算** ─────────────────────────────
//
// 阴阳师桌面版 PerMonitorV2 + 125% 缩放：Maa 的 Win32 截图走 PrintWindow 拿到物理像素
// 1278×720，而客户区是 1136×640，差 1.125 倍。乍看点击会整体偏右下，但实测
// **Maa 框架内部已经按 image_size → client_size 换算过输入坐标**：
//
//   - 2026-12-01 实测：tap 传入识别得到的截图坐标 (472,533)，游戏准确选中第 3 列卡片；
//     若在 agent 侧再乘 0.888，落点变成 (419,473)，反而全部点空。
//   - 同一轮「按图片选人」也一直是 1px 精度，说明这条路本来就是对的。
//
// 所以这里只做**诊断日志**，绝不参与坐标变换。以后再遇到"点了没反应"，先查别的：
// 界面是否被点击打乱、目标格是否真的在热区、是不是需要拖拽而不是点击。

var screenScaleLogged bool

// logScreenScale 首次调用时打印「截图尺寸 / 客户区尺寸」，用于确认 DPI 缩放实际值。
func logScreenScale(img image.Image) {
	if img == nil || screenScaleLogged {
		return
	}
	hwnd := findGameWindow("阴阳师")
	if hwnd == 0 {
		return
	}
	cw, ch := clientSize(hwnd)
	b := img.Bounds()
	if cw <= 0 || ch <= 0 || b.Dx() <= 0 || b.Dy() <= 0 {
		return
	}
	logf("坐标系：截图 %dx%d / 客户区 %dx%d（比例 %.3f，Maa 内部负责换算，agent 原样下发）",
		b.Dx(), b.Dy(), cw, ch, float64(b.Dx())/float64(cw))
	screenScaleLogged = true
}

// tap 在共享控制器上点击 (x,y)，best-effort：控制器不可用时返回 false。
// 入参是识别得到的**截图坐标**，直接下发（Maa 内部换算，见上面的说明）。
func tap(ctx *maa.Context, x, y int32) bool {
	ctrl := controllerOf(ctx)
	if ctrl == nil {
		return false
	}
	job, err := ctrl.PostClick(x, y)
	if err != nil {
		logf("tap(%d,%d) post failed: %v", x, y, err)
		return false
	}
	return job.Wait().Success()
}

// swipe 在共享控制器上从 (x1,y1) 滑到 (x2,y2)，best-effort。入参同样是截图坐标。
func swipe(ctx *maa.Context, x1, y1, x2, y2 int32, d time.Duration) bool {
	ctrl := controllerOf(ctx)
	if ctrl == nil {
		return false
	}
	job, err := ctrl.PostSwipe(x1, y1, x2, y2, d)
	if err != nil {
		logf("swipe post failed: %v", err)
		return false
	}
	return job.Wait().Success()
}

// controllerOf 从回调 context 取到共享控制器（agent 进程经 IPC 转发）。
func controllerOf(ctx *maa.Context) *maa.Controller {
	if ctx == nil {
		return nil
	}
	tasker := ctx.GetTasker()
	if tasker == nil {
		return nil
	}
	return tasker.GetController()
}

// resolution 取当前分辨率，best-effort。
func resolution(ctx *maa.Context) (int32, int32, bool) {
	ctrl := controllerOf(ctx)
	if ctrl == nil {
		return 0, 0, false
	}
	w, h, err := ctrl.GetResolution()
	if err != nil {
		return 0, 0, false
	}
	return w, h, true
}

// unmarshalParam 解析 custom_action_param / custom_recognition_param（JSON 字符串）。
func unmarshalParam[T any](raw string) (T, error) {
	var out T
	if raw == "" {
		return out, nil
	}
	err := json.Unmarshal([]byte(raw), &out)
	return out, err
}

// containsFold 判断 s 是否包含 sub（忽略 ASCII 大小写）。
func containsFold(s, sub string) bool {
	if sub == "" {
		return true
	}
	return strings.Contains(strings.ToLower(s), strings.ToLower(sub))
}
