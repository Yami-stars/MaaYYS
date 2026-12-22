package main

import (
	"encoding/json"
	"os"
	"strconv"
	"strings"
	"testing"
	"unsafe"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
	"github.com/MaaXYZ/maa-framework-go/v4/controller/win32"
)

// TestLiveProbeRecommend 是「只跑一个 pipeline 节点」的真机探针：
// 不进游戏流程、不点任何东西，只抓当前画面跑一遍指定节点，用来校准坐标/看日志。
//
// 用法（游戏停在选人页时）：
//
//	MAA_LIVE_PROBE=1 \
//	MAA_LIBDIR=<bin 目录> MAA_PACK=<bin>/resource_pack/base MAA_HWND=<窗口句柄> \
//	go test -run TestLiveProbeRecommend -v ./...
func TestLiveProbeRecommend(t *testing.T) {
	if os.Getenv("MAA_LIVE_PROBE") == "" {
		t.Skip("未设置 MAA_LIVE_PROBE=1，跳过真机探针")
	}
	libDir := mustEnv(t, "MAA_LIBDIR")
	pack := mustEnv(t, "MAA_PACK")
	hwndVal, err := strconv.ParseUint(mustEnv(t, "MAA_HWND"), 10, 64)
	if err != nil {
		t.Fatalf("MAA_HWND 解析失败: %v", err)
	}
	entry := os.Getenv("MAA_ENTRY")
	if entry == "" {
		entry = "式神委派-识别推荐式神"
	}

	if err := maa.Init(maa.WithLibDir(libDir)); err != nil {
		t.Fatalf("maa.Init: %v", err)
	}
	defer func() { _ = maa.Release() }()

	res, err := maa.NewResource()
	if err != nil {
		t.Fatalf("NewResource: %v", err)
	}
	defer func() { _ = res.Destroy() }()
	if job, err := res.PostBundle(pack); err != nil {
		t.Fatalf("PostBundle: %v", err)
	} else if !job.Wait().Success() {
		t.Fatalf("bundle 加载失败: %s", pack)
	}
	if err := res.RegisterCustomAction("DelegationRecommend", maa.CustomActionFunc(actDelegationRecommend)); err != nil {
		t.Fatalf("注册自定义动作: %v", err)
	}
	if err := res.RegisterCustomAction("DelegationDispatch", maa.CustomActionFunc(actDelegationDispatch)); err != nil {
		t.Fatalf("注册自定义动作: %v", err)
	}
	if err := res.RegisterCustomAction("DelegationPickTask", maa.CustomActionFunc(actDelegationPickTask)); err != nil {
		t.Fatalf("注册自定义动作: %v", err)
	}
	// 只跑这一个节点：next / on_error 都清空，避免接着走「闪烁选人 → 出发」把游戏点乱。
	override := map[string]any{
		entry: map[string]any{"next": []string{}, "on_error": []string{}},
	}
	// 调试：MAA_NAMES="葛叶|辉夜姬" 时直接给定名字（跳过 OCR），用于校准点选。
	// MAA_IMAGES="a.png|b.png" 按图片选人（跳过 OCR 和名字映射，直接拿这些图当模板）。
	// MAA_PARAMS='{"strategy":"name","dry_run":true}' 可覆盖/追加任意参数（计时与调参用）。
	names := os.Getenv("MAA_NAMES")
	images := os.Getenv("MAA_IMAGES")
	spec := os.Getenv("MAA_PARAMS")
	if names != "" || images != "" || spec != "" {
		params := map[string]any{
			"click":         true,
			"strip_roi":     []int{155, 480, 800, 180},
			"ref":           []int{1280, 720},
			"template_root": "式神头像",
			"min_points":    15,
			"max_click":     6,
			"dry_run":       true,
		}
		if names != "" {
			params["names"] = strings.Split(names, "|")
			t.Logf("用指定名字跑：%s", names)
		}
		if images != "" {
			params["images"] = strings.Split(images, "|")
			t.Logf("按图片跑：%s", images)
		}
		if spec != "" {
			var extra map[string]any
			if err := json.Unmarshal([]byte(spec), &extra); err != nil {
				t.Fatalf("MAA_PARAMS 解析失败: %v", err)
			}
			for k, v := range extra {
				params[k] = v
			}
			t.Logf("附加参数：%s", spec)
		}
		// 可选：MAA_CARDS="7,106;119,218" 显式给卡片左右边界（相对 strip_roi 左边）。
		if spec := os.Getenv("MAA_CARDS"); spec != "" {
			var cards [][]int
			for _, pair := range strings.Split(spec, ";") {
				kv := strings.Split(pair, ",")
				if len(kv) != 2 {
					continue
				}
				a, errA := strconv.Atoi(kv[0])
				b, errB := strconv.Atoi(kv[1])
				if errA != nil || errB != nil {
					continue
				}
				cards = append(cards, []int{a, b})
			}
			params["cards"] = cards
			t.Logf("显式卡片边界 %d 列", len(cards))
		}
		override[entry] = map[string]any{
			"next":                 []string{},
			"on_error":             []string{},
			"custom_action_param": params,
		}
	}
	if err := res.OverridePipeline(override); err != nil {
		t.Fatalf("OverridePipeline: %v", err)
	}

	// 用 uintptr 中转，避免 vet 的 unsafe.Pointer 误用告警。
	var hwndPtr unsafe.Pointer
	*(*uintptr)(unsafe.Pointer(&hwndPtr)) = uintptr(hwndVal)
	ctrl, err := maa.NewWin32Controller(
		hwndPtr,
		win32.ScreencapBackground,
		win32.InputPostMessage,
		win32.InputPostMessage,
	)
	if err != nil {
		t.Fatalf("NewWin32Controller: %v", err)
	}
	if job, err := ctrl.PostConnect(); err != nil {
		t.Fatalf("PostConnect: %v", err)
	} else if !job.Wait().Success() {
		t.Fatalf("控制器连接失败")
	}

	tasker, err := maa.NewTasker()
	if err != nil {
		t.Fatalf("NewTasker: %v", err)
	}
	defer func() { _ = tasker.Destroy() }()
	if err := tasker.BindResource(res); err != nil {
		t.Fatalf("BindResource: %v", err)
	}
	if err := tasker.BindController(ctrl); err != nil {
		t.Fatalf("BindController: %v", err)
	}

	job, err := tasker.PostTask(entry)
	if err != nil {
		t.Fatalf("PostTask: %v", err)
	}
	status := job.Wait()
	t.Logf("节点 %s 结束: %v", entry, status)
	if !status.Success() {
		t.Fatalf("节点执行失败")
	}
}

func mustEnv(t *testing.T, key string) string {
	t.Helper()
	v := os.Getenv(key)
	if v == "" {
		t.Fatalf("缺少环境变量 %s", key)
	}
	return v
}
