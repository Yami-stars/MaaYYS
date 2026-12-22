// 式神委派「选人调度」：把「识别推荐式神 → 按图片选人 → 达成率判定 → 拖拽替换」
// 串成一个原子动作，供 pipeline 直接调用。
//
// 与 DelegationRecommend 的分工：
//   - DelegationRecommend 只负责「在卡片条里找一个式神并点一下」；
//   - DelegationDispatch 负责整局选人：填满 / 读达成率 / 不达标就拖拽换人 / 按勾选框决定是否继续。
//
// 两条铁律来自真机实测（2026-12-01）：
//  1. 已选中的卡片点不取消 —— 唯一换人手段是把卡片条里的式神**拖到上方出战位**；
//  2. 达成率只在**满员**后才显示，文案是「达成率>=100%」或「达成率80%~90%」这类区间。
package main

import (
	"encoding/json"
	"fmt"
	"image"
	"math"
	"os"
	"regexp"
	"sort"
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const delegationDispatchName = "DelegationDispatch"

type dispatchParams struct {
	// Ref 参考分辨率（本动作按 1136×640 量取，默认即此值）。
	Ref []int `json:"ref"`
	// Slots 5 个出战位中心（ref 坐标）。
	Slots [][]int `json:"slots"`
	// StripROI 卡片条区域（ref 坐标）。
	StripROI []int `json:"strip_roi"`
	// Cards 卡片列左右边界（ref 坐标，整图绝对坐标），用于把匹配框吸附到某张卡。
	Cards [][]int `json:"cards"`
	// BadgeDY / BadgeY 战字徽标取样区：x 取 [列右-BadgeDX, 列右]，y 取 BadgeY 区间。
	BadgeDX int   `json:"badge_dx"`
	BadgeY  []int `json:"badge_y"`
	// RateROI 达成率文字区域（ref 坐标）。
	RateROI []int `json:"rate_roi"`
	// Advisors 推荐式神名；AdvisorImages 名字→半身像路径（运行时由 BustIndex 兜底解析）。
	Advisors []string `json:"advisors"`
	// AdvisorROI 右上角推荐式神名字那一行的位置（ref 坐标）；Advisors 为空时按它 OCR 自动读取。
	AdvisorROI []int `json:"advisor_roi"`
	// MaxPages 卡片条最多往左翻几屏（一屏 7 张，卡池大的号要翻好几次）。
	MaxPages      int               `json:"max_pages"`
	AdvisorImages map[string]string `json:"advisor_images"`
	BustIndex     string            `json:"bust_index"`
	// TemplateW 模板缩放宽度（接近卡片宽度匹配框才收敛到单卡）。
	TemplateW int     `json:"template_width"`
	MinPoints int     `json:"min_points"`
	Up        int     `json:"up"`
	Ratio     float64 `json:"ratio"`
	// ForceDepart 勾选框「成功率未满百分百依旧出发」。
	ForceDepart bool `json:"force_depart"`
	// RequireSoul 选人前先确认卡片里有这个式神（虫之印要求巫蛊师）。为空表示不检查。
	RequireSoul string `json:"require_soul"`
	// RequireSoulPriority 找到 RequireSoul 后先把它点满员，再补推荐式神（虫之印专用）。
	RequireSoulPriority bool `json:"require_soul_priority"`
	// ForceReplace 仅测试用：达成率已达标也强制走一遍替换分支（验证拖拽）。
	ForceReplace bool `json:"force_replace"`
	// Hwnd 游戏窗口句柄（拖拽要用 PostMessage 直接发消息）。
	Hwnd uintptr `json:"hwnd"`
	// DryRun 只判定不点击（调试用）。
	DryRun bool `json:"dry_run"`
	// DebugDir 非空时把关键帧落盘。
	DebugDir string `json:"debug_dir"`
	// Frames / FrameMs / BlinkThreshold 推荐式神「边框闪烁」采样参数。
	Frames         int     `json:"frames"`
	FrameMs        int     `json:"frame_ms"`
	BlinkThreshold float64 `json:"blink_threshold"`
	// MatchMode 推荐式神定位方式：strip（整条匹配后吸附列，默认）/ card（逐列裁切匹配）。
	MatchMode string `json:"match_mode"`
	// AdvisorMinPoints 推荐式神匹配的**专用**阈值（默认 55，比普通 MinPoints 高很多）。
	// 2026-12-04 实测：真匹配（座敷童子·觉醒）86 点，而颜色相近的无关式神（青色多臂）
	// 也能到 49 点 —— 阈值 25 会把它们当成推荐式神选中（用户看到「上去了海坊主」一类）。
	AdvisorMinPoints int `json:"advisor_min_points"`
	// UseBlink 是否允许「边框闪烁」当兜底。默认 false —— 只认半身像模板。
	// 闪烁只能说「这列在闪」，说不出闪的是谁，实测会把卡面自带光效的普通卡当推荐点进去。
	UseBlink bool `json:"use_blink"`
	// 翻卡片条的拖拽参数：要慢，太快游戏会跳卡（童女实测被跳过）。
	DragSteps  int `json:"drag_steps"`
	DragStepMS int `json:"drag_step_ms"`
	// 把卡拖到出战位的参数：**必须独立且要快**。
	// 2026-12-04 实测：复用翻页的 80 步×25ms（2 秒）拖到第一个出战位（只走 ~145px），
	// 每步不到 2px，游戏当成「按住不动」而非拖拽，替换失败。快拖默认 20 步×8ms。
	PlaceSteps  int `json:"place_steps"`
	PlaceStepMS int `json:"place_step_ms"`
	// 卡片条复位：连点两次左下「全部」（展开菜单→收起），间隔约 1 秒。
	// 坐标按 ref 1136×640 量取：左下角 全部 (53,585)。
	FilterAll []int `json:"filter_all"`
	FilterR   []int `json:"filter_r"` // 兼容旧配置，已不再使用
	// 两次「全部」点击之间的间隔（毫秒），默认 1000。
	ResetGapMS int `json:"reset_gap_ms"`
}

type dispatch struct {
	p    dispatchParams
	refW int
	refH int
	ox   int // 游戏画面在截图里的左上角（Maa 截图会留黑边）
	oy   int
	sx   float64 // ref → 截图的缩放（内容区尺寸 / ref）
	sy   float64
	hwnd uintptr
	cw   int // 客户区尺寸（拖拽用）
	ch   int
	tpls map[string][]string // 名字 → 已缩放的全部皮肤模板路径
	// cards0 卡片网格的基准位置（未平移）。p.Cards 会在每屏对齐时整体平移，
	// 这里留一份原值，翻页后再从它加偏移算回去。
	cards0 [][]int
	// baseAnchors 基准页（卡片条最左端）上「卡片上边框亮段起点」的截图 x 坐标。
	// 每屏拿本屏的锚点跟它对齐，就能反推整屏横向偏移。
	baseAnchors []int
	// shiftX 当前卡片网格相对基准的横向偏移（ref 像素）。
	shiftX int
	// baseShift 基准页自身的相位修正：复位不完美时，第一屏可能本身就偏了几十像素。
	baseShift int
	// landmarks 每屏对齐用的地标模板集。
	//
	// 为什么是「多套」而不是一套：卡片地标（底部等级数字条、左上角菱形徽标）的**形状固定、
	// 配色随品级变**（N 白 / R 黄绿 / SR 蓝 / SSR 紫 / SP 红金），灰度 NCC 实测跨品级只有
	// 0.02~-0.15——一套模板只能覆盖同一种外观，翻页遇到别的品级就一个锚点都找不到
	// （2026-12-08 实测：达摩池与 R 卡池用 SSR 模板扫出来全是 0 锚点，对齐直接退回基准）。
	// 所以按「每张卡各裁一套 + 外观去重」累积，并允许运行时在翻页后补新外观。
	landmarks []landmark
	// requiredSoulCount 检查阶段数到的 RequireSoul 只数（R 品阶筛选后逐屏得的）。
	requiredSoulCount int
	// requiredSoulTpls RequireSoul 的全部皮肤模板（检查时算一次，选人时复用）。
	requiredSoulTpls []string
}

// landmark 一套「卡片地标」灰度模板（零均值）。
type landmark struct {
	gray []float32
	w, h int
	norm float64
	// dx 左边界相对卡片左边界的偏移（ref 像素）。
	dx int
	// cx 中心相对卡片左边界的偏移（ref 像素）。锚点统一归一到「卡左」，多套模板才能合并。
	cx int
	// y0/y1 本模板的纵向扫描范围（ref 坐标）。
	y0, y1 int
	// src 取自基准页第几列（-1 表示运行时新采），仅用于日志。
	src int
}

// actDelegationDispatch 在「式神选择」界面完成整局选人。
func actDelegationDispatch(ctx *maa.Context, arg *maa.CustomActionArg) (ok bool) {
	p, err := unmarshalParam[dispatchParams](arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", delegationDispatchName, err)
		return false
	}
	d := &dispatch{p: p}
	d.applyDefaults()

	img, err := grabScreen(ctx)
	if err != nil {
		logf("%s: 截图失败: %v", delegationDispatchName, err)
		return false
	}
	d.ox, d.oy, d.sx, d.sy = contentScale(img, d.refW, d.refH)
	d.hwnd = p.Hwnd
	if d.hwnd == 0 {
		d.hwnd = findGameWindow("阴阳师")
	}
	if !ensureWindow(d.hwnd) {
		logf("%s: 游戏窗口不可用（句柄 %d），请先把游戏窗口还原", delegationDispatchName, d.hwnd)
		return false
	}
	time.Sleep(400 * time.Millisecond)
	if !ensureWindow(d.hwnd) {
		return false
	}
	// 窗口可能是刚被还原的，重新截一张
	if img2, e2 := grabScreen(ctx); e2 == nil {
		img = img2
		d.ox, d.oy, d.sx, d.sy = contentScale(img, d.refW, d.refH)
	}
	d.cw, d.ch = clientSize(d.hwnd)
	if p.DebugDir != "" {
		saveDebugPNG(p.DebugDir, "dispatch", img)
	}
	logf("%s: 截图 %dx%d，客户区 %dx%d，出战位 %d 个，勾选框(未满也出发)=%v",
		delegationDispatchName, img.Bounds().Dx(), img.Bounds().Dy(), d.cw, d.ch, len(d.p.Slots), p.ForceDepart)

	// 推荐名单兜底：没从参数里拿到就自己 OCR 右上角的推荐式神名字。
	// 之前这条是断的——`式神委派-识别推荐式神` 节点 OCR 完并不会把名字传给本节点，
	// 生产配置里 advisors 一直是空，只能靠边框闪烁猜，猜出来的是「哪列在闪」而不是「闪的是谁」。
	if len(d.p.Advisors) == 0 {
		if names := d.ocrAdvisors(ctx, img); len(names) > 0 {
			d.p.Advisors = names
			logf("%s: 自动读取推荐式神 %d 种：%s", delegationDispatchName, len(names), strings.Join(names, "、"))
		} else {
			logf("%s: 没读到推荐式神名字，退回边框闪烁定位", delegationDispatchName)
		}
	} else {
		logf("%s: 使用参数里的推荐式神 %d 种：%s", delegationDispatchName, len(d.p.Advisors),
			strings.Join(d.p.Advisors, "、"))
	}

	// ── 阶段 0：先看现在是否已经满员（可能上次跑了一半） ──
	// 用出战位数，不用卡片条战字数 —— 卡片条会滚，战字经常不在屏幕上。
	sel := d.selFlags(img)
	logf("%s: 当前已选 %d 人", delegationDispatchName, d.filledCount(img))

	// ── 阶段 0.5：特定委派的式神门槛（虫之印必须有巫蛊师）──
	// 首选读前置节点 DelegationRequireSoulGate 的结果：它挂在 式神委派10 之后，
	// 已经点「全部」→「R」→逐屏数巫蛊师→恢复「全部」，模板也缓存好了。
	// 这样门槛检查不参与三个 DirectHit 调度节点的竞争（2026-12-08 五次真机的教训）。
	// 没有前置节点时才回退到旧的就地检查（兼容别的入口）。
	if gateState.active && len(gateState.tpls) > 0 {
		// 前置门槛已经筛过 R、数过巫蛊师、恢复过「全部」并缓存了模板。
		// 三个调度节点是 DirectHit 兄弟，命中的多半是普通版（参数里没有 require_soul），
		// 所以这里无条件读 gateState，谁命中都能拿到巫蛊师优先名单。
		p.RequireSoul = gateState.name
		p.RequireSoulPriority = true
		d.p = p
		d.requiredSoulCount = gateState.count
		d.requiredSoulTpls = append([]string(nil), gateState.tpls...)
		gateState.active = false // 一次性消费，别让下一个委派误用
		logf("%s: 复用前置门槛结果：%s ×%d（优先上阵）", delegationDispatchName, p.RequireSoul, d.requiredSoulCount)
	} else if p.RequireSoul != "" {
		n, ok := d.countRequireSoul(ctx, img, p.RequireSoul)
		if !ok || n == 0 {
			logf("阴阳师大人未拥有%s，已跳过该委托", p.RequireSoul)
			return false
		}
		d.requiredSoulCount = n
		logf("%s: 就地检查确认拥有 %s ×%d，恢复「全部」筛选", delegationDispatchName, p.RequireSoul, n)
	}

	if img2, sel2 := d.settle(ctx); img2 != nil {
		img, sel = img2, sel2
		logf("%s: 卡片条已复位，当前已选 %d 人", delegationDispatchName, d.filledCount(img))
	}

	// ══ 流程按用户 2026-12-01 指定的 5 步走 ══
	// 1. 识别推荐式神（上面 ocrAdvisors 已完成）
	// 2. 复位卡片条：拖回最左端（上面 settle 已完成）
	// 3. 从左往右点推荐式神直到满员（半身像模板匹配，扫完所有屏）
	// 4. 满员后读达成率，100% → 结束（由下游节点点「出发」）
	// 5. 不足 100% / 扫完全部仍未满员 → 复位 → 从右往左替换 → 100% 就结束，
	//    仍不足则按勾选框「成功率未满百分百依旧出发」决定

	// ── 第 2.5 步：特定委派要求式神优先上阵（虫之印的巫蛊师）──
	// 先把所有 RequireSoul 点上去（卡池里同一只式神可能有多张，能同时上阵），
	// 没满员的部分再交给第 3 步的推荐式神补。
	if p.RequireSoul != "" && p.RequireSoulPriority && len(d.requiredSoulTpls) > 0 {
		filled, img2, sel2 := d.fillRequiredSoul(ctx, img, sel)
		img, sel = img2, sel2
		logf("%s: 优先上阵 %s 后 %d/%d", delegationDispatchName, p.RequireSoul, filled, len(p.Slots))
	}

	// ── 第 3 步：用推荐式神从左往右填满 ──
	filled, err := d.fillAdvisors(ctx, img, sel)
	if err != nil {
		logf("%s: 填充失败: %v", delegationDispatchName, err)
		return false
	}
	img = filled
	sel = d.selFlags(img)
	if n := d.filledCount(img); n < len(p.Slots) {
		logf("%s: 推荐式神扫完全部后仍未满员（%d/%d），用未出战的式神补位", delegationDispatchName, n, len(p.Slots))
		img, sel = d.fillAny(ctx, img, sel)
	}
	if n := d.filledCount(img); n < len(p.Slots) {
		logf("%s: 队伍仍未满员（%d/%d），放弃本次委派", delegationDispatchName, n, len(p.Slots))
		return false
	}
	logf("%s: 队伍已满员 %d/%d", delegationDispatchName, d.filledCount(img), len(d.p.Slots))

	// ── 第 4 步：读达成率 ──
	text, enough := d.readRate(ctx, img)
	logf("%s: 达成率 → %q（达标=%v）", delegationDispatchName, text, enough)
	if enough && !p.ForceReplace {
		logf("%s: 达成率已达 100%%，选人结束（出发由下游节点点击）", delegationDispatchName)
		return true
	}

	// ── 第 5 步：复位卡片条，从右往左逐一替换 ──
	if d.p.DryRun {
		logf("%s: [dry] 跳过替换（不达标也未满 100%%）", delegationDispatchName)
		return p.ForceDepart
	}
	img, sel = d.replaceFromRight(ctx, img, sel)
	text, enough = d.readRate(ctx, img)
	logf("%s: 替换后达成率 → %q（达标=%v）", delegationDispatchName, text, enough)
	if enough {
		logf("%s: 替换后达成率已达 100%%，选人结束（出发由下游节点点击）", delegationDispatchName)
		return true
	}

	// ── 第 5 步后半：仍然不达标，按勾选框决定 ──
	if p.ForceDepart {
		logf("%s: 达成率未满 100%%（%s），已勾选「成功率未满百分百依旧出发」，继续", delegationDispatchName, text)
		return true
	}
	logf("%s: 达成率未满 100%%（%s），未勾选「成功率未满百分百依旧出发」，返回", delegationDispatchName, text)
	return false
}

func (d *dispatch) applyDefaults() {
	if len(d.p.Ref) == 2 && d.p.Ref[0] > 0 {
		d.refW, d.refH = d.p.Ref[0], d.p.Ref[1]
	} else {
		d.refW, d.refH = 1136, 640
	}
	if len(d.p.Slots) == 0 {
		// 实测（2026-12-04 真机 1136×640）：5 个白色纸人的中心是
		// x=104/334/557/786/1012、y≈364（包围盒 y 334~394）。
		// 旧值 y=345 落在纸人包围盒上沿，拖拽落点经常「差一口气」（第 1、2 位实测失败）。
		d.p.Slots = [][]int{{104, 364}, {334, 364}, {557, 364}, {786, 364}, {1012, 364}}
	}
	if len(d.p.StripROI) != 4 {
		d.p.StripROI = []int{130, 420, 850, 145}
	}
	if len(d.p.Cards) == 0 {
		// 实测：卡片上边框行 y=433，7 张卡左边界 140、右边界 244，间距 120（宽 104）。
		// 旧值 {120,240} 每张卡都往左偏了 20px —— 裁出来的是「上一张卡的右边缘 + 本卡左 85%」，
		// 匹配点被削掉三成；拖拽起点也落在卡片最左侧边框上，抓不稳。
		d.p.Cards = [][]int{
			{140, 244}, {260, 364}, {380, 484}, {500, 604},
			{620, 724}, {740, 844}, {860, 964},
		}
	}
	if d.p.BadgeDX <= 0 {
		// 「战」字徽标检测区左边距（相对卡片左边界）。实测徽标落在卡片左 +25~+95，
		// 取 40 时已选卡稳定 130~150 像素、未选恒为 0（50 会把左侧一截切掉，只剩 90 多）。
		d.p.BadgeDX = 40
	}
	if len(d.p.BadgeY) != 2 {
		d.p.BadgeY = []int{495, 550}
	}
	if len(d.p.RateROI) != 4 {
		d.p.RateROI = []int{420, 75, 320, 70}
	}
	if len(d.p.AdvisorROI) != 4 {
		d.p.AdvisorROI = []int{795, 115, 305, 28}
	}
	if d.p.TemplateW <= 0 {
		d.p.TemplateW = 150
	}
	if d.p.MinPoints <= 0 {
		d.p.MinPoints = 10
	}
	if d.p.Up <= 0 {
		d.p.Up = 3
	}
	if d.p.Ratio <= 0 {
		d.p.Ratio = 0.75
	}
	if d.p.Frames <= 0 {
		d.p.Frames = 9
	}
	if d.p.FrameMs <= 0 {
		d.p.FrameMs = 180
	}
	if d.p.BlinkThreshold <= 0 {
		d.p.BlinkThreshold = 22
	}
	if d.p.MaxPages <= 0 {
		d.p.MaxPages = 6
	}
	if d.p.DragSteps <= 0 {
		// 原来 26×14ms≈0.36s，结算动画没跟上会跳过童女等式神；放慢到 ~2s。
		d.p.DragSteps = 80
	}
	if d.p.DragStepMS <= 0 {
		d.p.DragStepMS = 25
	}
	if d.p.AdvisorMinPoints <= 0 {
		// 2026-12-04 真机 + 离线全库扫描标定：推荐式神真匹配 69~89 点，
		// 全 275 个式神里最像的无关卡最多 18 点（同色系白发卡 28 点）。
		// 45 既能过真匹配，又把 28 点那类误判挡在外面（原 55 会把 50 多点的真匹配也丢掉）。
		d.p.AdvisorMinPoints = 45
	}
	// 放置拖拽必须快：短距离慢拖会被当成「按住不动」，游戏不触发换人。
	if d.p.PlaceSteps <= 0 {
		d.p.PlaceSteps = 20
	}
	if d.p.PlaceStepMS <= 0 {
		d.p.PlaceStepMS = 8
	}
	if len(d.p.FilterAll) != 2 {
		d.p.FilterAll = []int{53, 585}
	}
	if d.p.ResetGapMS <= 0 {
		d.p.ResetGapMS = 1000
	}
	d.tpls = map[string][]string{}
	d.initCardBase()
}

// initCardBase 存一份卡片网格基准（后面每屏对齐都在它基础上加偏移）。
func (d *dispatch) initCardBase() {
	d.cards0 = make([][]int, len(d.p.Cards))
	for i, c := range d.p.Cards {
		if len(c) != 2 {
			continue
		}
		d.cards0[i] = []int{c[0], c[1]}
	}
	d.shiftX = 0
}

// ───────────────────────── 选人 ─────────────────────────

// fillAdvisors 逐个点选推荐式神，直到满员或把整个卡片条翻完。
//
// 两个必须做对的地方（都是真机撞出来的）：
//
//  1. **卡片条只显示 7 张，必须往左拖才能看到后面的式神**。
//     只扫第一屏的话，后面第 8、9、10… 张里的推荐式神永远找不到，
//     表现就是「推荐式神不够填满」→ 直接拿普通式神补位（实测伊吹的藤球只填进 3~4 个）。
//     所以找不到就 `pageLeft` 翻一屏，翻到画面不再变化为止。
//  2. **点选后卡片条会自己横滚**，而徽标/闪烁都按固定屏幕列算。
//     每轮都要重新截图重算 `sel`，点过但没成功的列记进 `tried`，避免原地打转。
func (d *dispatch) fillAdvisors(ctx *maa.Context, img *image.RGBA, sel []bool) (*image.RGBA, error) {
	maxSlots := len(d.p.Slots)
	maxPages := d.p.MaxPages
	if maxPages <= 0 {
		maxPages = 6
	}

	// 不再单独复位：调用前的 settle() 已经点过两次「全部」把条拉到最左。
	// 2026-12-04 实测这里再复位一次会连点 4 下、白等约 2 秒。
	filled := d.filledCount(img)
	tried := make([]bool, len(d.p.Cards)) // 这一屏点过但没选中的列
	pages := 1

	for round := 0; round < maxSlots*maxPages; round++ {
		if filled >= maxSlots {
			break
		}
		skip := mergeFlags(sel, tried)

		// 有推荐名单时**优先按名字匹配**：名单是「种类」不是「只数」，
		// 卡池里同一只式神可能有多张卡（可以同时上 5 只姑获鸟），逐列匹配能一张不漏。
		// 闪烁默认关闭（UseBlink=false）：它只能说「这列在闪」，说不出闪的是谁。
		col, name := -1, ""
		if len(d.p.Advisors) > 0 {
			col, name = d.findAdvisorColumn(ctx, img, skip)
		}
		if col < 0 && d.p.UseBlink {
			col, name = d.findBlinkColumn(ctx, skip)
		}

		if col < 0 {
			// 这一屏确实没有可点的推荐了 → 往左翻一屏继续找。
			if pages >= maxPages {
				logf("%s: 已翻 %d 屏，达到上限", delegationDispatchName, pages)
				break
			}
			next, moved := d.pageLeft(ctx, img)
			pages++
			if next == nil {
				break
			}
			img = next
			// 惯性滚动停在哪是随机的：先按卡片边框锚点把列号重新对齐，再判读战字。
			d.alignCards(img)
			sel = d.selFlags(img)
			tried = make([]bool, len(d.p.Cards))
			if !moved {
				logf("%s: 卡片条已到最右端（共 %d 屏），后面没有更多式神了", delegationDispatchName, pages-1)
				break
			}
			logf("%s: 卡片条往左翻一屏（第 %d 屏）", delegationDispatchName, pages)
			continue
		}

		cx, cy := d.cardCenter(col)
		logf("%s: 点选推荐式神 %s（第 %d 列 @%d,%d）", delegationDispatchName, name, col+1, cx, cy)
		if d.p.DryRun {
			sel[col] = true
			filled++
			continue
		}
		tap(ctx, int32(cx), int32(cy))
		time.Sleep(700 * time.Millisecond)
		next, err := grabScreen(ctx)
		if err != nil {
			return img, err
		}
		img = next
		sel = d.selFlags(img)
		// 判定「点中了没有」看**出战位数变化**，不看这一列的战字：
		// 点完之后卡片条会横滚，那张卡很可能已经不在原来的列上了。
		if now := d.filledCount(img); now > filled {
			filled = now
			logf("%s:   已选 %d/%d", delegationDispatchName, filled, maxSlots)
		} else {
			if col < len(tried) {
				tried[col] = true
			}
			logf("%s:   第 %d 列点了没增加出战数（%s），跳过该列", delegationDispatchName, col+1, name)
		}
	}
	return img, nil
}

// mergeFlags 把「已选中」和「本屏已试过」合成一份跳过表。
func mergeFlags(sel, tried []bool) []bool {
	n := len(sel)
	if len(tried) > n {
		n = len(tried)
	}
	out := make([]bool, n)
	for i := 0; i < n; i++ {
		if i < len(sel) && sel[i] {
			out[i] = true
		}
		if i < len(tried) && tried[i] {
			out[i] = true
		}
	}
	return out
}

// fillAny 推荐式神不够时，用未选中的普通式神补满（同样要会翻页）。
func (d *dispatch) fillAny(ctx *maa.Context, img *image.RGBA, sel []bool) (*image.RGBA, []bool) {
	maxSlots := len(d.p.Slots)
	maxPages := d.p.MaxPages
	if maxPages <= 0 {
		maxPages = 6
	}
	filled := d.filledCount(img)
	tried := make([]bool, len(d.p.Cards))
	pages := 1

	for round := 0; round < maxSlots*maxPages; round++ {
		if filled >= maxSlots {
			break
		}
		skip := mergeFlags(sel, tried)
		col := firstFalse(skip)
		if col < 0 {
			if pages >= maxPages {
				break
			}
			next, moved := d.pageLeft(ctx, img)
			pages++
			if next == nil {
				break
			}
			img = next
			d.alignCards(img)
			sel = d.selFlags(img)
			tried = make([]bool, len(d.p.Cards))
			if !moved {
				break
			}
			continue
		}
		cx, cy := d.cardCenter(col)
		logf("%s: 补位点选第 %d 列 @%d,%d", delegationDispatchName, col+1, cx, cy)
		if d.p.DryRun {
			sel[col] = true
			filled++
			continue
		}
		tap(ctx, int32(cx), int32(cy))
		time.Sleep(700 * time.Millisecond)
		next, err := grabScreen(ctx)
		if err != nil {
			break
		}
		img = next
		sel = d.selFlags(img)
		if now := d.filledCount(img); now > filled {
			filled = now
			logf("%s:   已选 %d/%d", delegationDispatchName, filled, maxSlots)
		} else if col < len(tried) {
			tried[col] = true
			logf("%s:   第 %d 列点了没增加出战数，跳过", delegationDispatchName, col+1)
		}
	}
	return img, sel
}

// scrollStripToStart 把卡片条复位到最左端。
//
// 2026-12-04 用户最终定的办法：连点两次左下「全部」——第一次展开筛选菜单，
// 第二次收起菜单，卡片条随之回到第一张。两次之间留约 1 秒（reset_gap_ms）。
// 坐标按 ref 1136×640 量取：全部 (53,585)。
func (d *dispatch) scrollStripToStart(ctx *maa.Context) *image.RGBA {
	d.tapRef(ctx, d.p.FilterAll)
	time.Sleep(time.Duration(d.p.ResetGapMS) * time.Millisecond)
	d.tapRef(ctx, d.p.FilterAll)
	time.Sleep(800 * time.Millisecond)
	img, err := grabScreen(ctx)
	if err != nil {
		return nil
	}
	// 双保险：点「全部」不保证把卡片条真的拉到第一张（实测页面计数确实回到 0，
	// 但只要有一次没拉到，后面所有列号就全错位，推荐式神永远匹配不到第一屏）。
	// 往右拖是**幂等**的——已经在最左端时画面不再变化，所以最多拖两次就能确认到位。
	for i := 0; i < 2; i++ {
		next, moved := d.pageRight(ctx, img)
		if next == nil || !moved {
			break
		}
		img = next
		logf("%s: 卡片条还没到最左端，往右再拖一次（第 %d 次）", delegationDispatchName, i+1)
	}
	return img
}

// pageRight 把卡片条往右拖，用于确认/回到第一张。返回新截图 + 是否真的动了。
func (d *dispatch) pageRight(ctx *maa.Context, before *image.RGBA) (*image.RGBA, bool) {
	cy := d.p.StripROI[1] + d.p.StripROI[3]/2
	from := d.p.StripROI[0] + 60
	to := d.p.StripROI[0] + d.p.StripROI[2] - 60
	if !d.dragRef(from, cy, to, cy, true) {
		return nil, false
	}
	time.Sleep(1200 * time.Millisecond)
	img, err := grabScreen(ctx)
	if err != nil {
		return nil, false
	}
	if d.stripSimilar(before, img) {
		return img, false
	}
	return img, true
}

// tapRef 把 ref 坐标换算成截图坐标后点击。
func (d *dispatch) tapRef(ctx *maa.Context, v []int) {
	if len(v) != 2 {
		return
	}
	tap(ctx, int32(d.px(float64(v[0]))), int32(d.py(float64(v[1]))))
}

// filledCount 数「出战位上有几个式神」——**不要用卡片条上的战字来数**。
//
// 卡片条会横滚，点完一张之后那张卡可能已经滚出屏幕，「战」字自然就看不见了；
// 靠它计数会把「已经选上」误判成「没选中」，进而重复点、最后误判队伍未满（2026-12-01 实测：
// 界面上 5 个位都满了，程序读出 0/5，然后狂点补位）。
//
// 判据：空位是白色纸人，取样框里近白像素占比 ≥ 0.32；放了式神之后不超过 0.21
// （连奉为达摩这种全身白的也就 0.211）。
func (d *dispatch) filledCount(img *image.RGBA) int {
	n := 0
	for _, s := range d.p.Slots {
		if len(s) != 2 {
			continue
		}
		if !d.slotEmpty(img, s[0], s[1]) {
			n++
		}
	}
	return n
}

// slotEmpty 判断第 (rx,ry) 个出战位是不是还空着（白色纸人）。
func (d *dispatch) slotEmpty(img *image.RGBA, rx, ry int) bool {
	cx := d.px(float64(rx))
	cy := d.py(float64(ry))
	half := int(22 * d.sx)
	if half < 12 {
		half = 12
	}
	b := img.Bounds()
	white, total := 0, 0
	for y := cy - half; y < cy+half; y++ {
		for x := cx - half; x < cx+half; x++ {
			if x < b.Min.X || y < b.Min.Y || x >= b.Max.X || y >= b.Max.Y {
				continue
			}
			r, g, bl, _ := img.At(x, y).RGBA()
			r8, g8, b8 := int(r>>8), int(g>>8), int(bl>>8)
			mx, mn := maxOf3(r8, g8, b8), minOf3(r8, g8, b8)
			if r8 > 185 && g8 > 185 && b8 > 185 && mx-mn < 45 {
				white++
			}
			total++
		}
	}
	if total == 0 {
		return false
	}
	return float64(white)/float64(total) >= 0.32
}

func maxOf3(a, b, c int) int {
	m := a
	if b > m {
		m = b
	}
	if c > m {
		m = c
	}
	return m
}

func minOf3(a, b, c int) int {
	m := a
	if b < m {
		m = b
	}
	if c < m {
		m = c
	}
	return m
}

// pageLeft 把卡片条往左拖一屏，看后面的式神。
//
// 卡片条一屏只显示 7 张，卡池大的号后面还有好几屏。不翻页就只能在头 7 张里找推荐，
// 找不到就误判「推荐式神不够」去补位（2026-12-01 实测伊吹的藤球只填进 3~4 个推荐）。
//
// 返回新截图 + 是否真的动了；画面几乎没变说明已经拖到最右端。
func (d *dispatch) pageLeft(ctx *maa.Context, before *image.RGBA) (*image.RGBA, bool) {
	cy := d.p.StripROI[1] + d.p.StripROI[3]/2
	from := d.p.StripROI[0] + d.p.StripROI[2] - 60
	to := d.p.StripROI[0] + 60
	if !d.dragRef(from, cy, to, cy, true) {
		return nil, false
	}
	// 慢拖 + 多等一会，让卡片条滚动动画停稳再判读（之前 700ms 会读到中间帧）。
	time.Sleep(1200 * time.Millisecond)
	img, err := grabScreen(ctx)
	if err != nil {
		return nil, false
	}
	if d.stripSimilar(before, img) {
		return img, false
	}
	return img, true
}

// ───────────────────────── 每屏对齐 ─────────────────────────
//
// 卡片条是**惯性滚动**的：拖 730px 实际停在哪是随机的。2026-12-07 实测连翻 8 屏，
// 相对基准页的网格偏差是 -64 / -11 / -44 …像素，第 3 屏甚至卡片互相叠着。
// 偏差 >40px 时固定列裁到的是「上一张卡右边缘 + 本卡左半截」，同一张卡 SIFT 点数
// 从 129 掉到 51（正好卡在阈值 45 边缘），于是推荐式神明明在屏幕上却匹配不到——
// 这是「第 2~5 屏一个都没认出」的真因，光把屏数加多没有意义。
//
// 对齐办法：把「卡片上边框亮段的起点」当锚点。锚点跟着卡片一起平移，
// 所以本屏锚点集合与基准页锚点集合做平移匹配，就能反推整屏横向偏移。
// 只扫卡片上边框那一窄条（ref y≈422~446）：名字行、体力行也在卡片条内，
// 但它们不是「一段接一段、接近整卡宽」的亮线，用长度上下限就能滤掉。

// detectCardAnchors 用地标模板集扫卡片条，返回本屏每张卡的**左边界估计 x**（截图坐标）。
//
// 返回卡左而不是「匹配框中心」：底条模板与徽标模板的中心偏移不同，只有归一到卡左，
// 不同模板给出的锚点才能放进同一个相位里比较、合并。
//
// 为什么不用「卡片上边框亮段」：Maa 截图里相邻卡片的边框高光会**连成一条**
// （实测 3 张卡的亮段并成一段 403px），按等间距亮段提取必然漏卡；而卡片底部那条
// 「等级/经验数字条」每张卡都有（形状固定、配色随品级），满级卡的「满」徽标也能顶上。
func (d *dispatch) detectCardAnchors(img *image.RGBA) []int {
	if len(d.landmarks) == 0 {
		return nil
	}
	strip, ok := d.stripRect(img)
	if !ok {
		return nil
	}
	minGap := int(mathMax(6, float64(d.cardsSpacing())*d.sx*0.4))
	var all []int
	for i := range d.landmarks {
		all = append(all, d.scanLandmark(img, strip, &d.landmarks[i])...)
	}
	if len(all) == 0 {
		return nil
	}
	sort.Ints(all)
	uniq := []int{all[0]}
	for _, a := range all[1:] {
		if a-uniq[len(uniq)-1] >= minGap {
			uniq = append(uniq, a)
		}
	}
	return d.phaseConsistent(uniq)
}

// scanLandmark 用一套模板横向扫一遍卡片条，返回命中的「卡左估计」。
func (d *dispatch) scanLandmark(img *image.RGBA, strip image.Rectangle, lm *landmark) []int {
	if lm == nil || lm.w <= 0 || lm.h <= 0 || lm.norm < 1e-6 {
		return nil
	}
	x0, x1 := strip.Min.X, strip.Max.X
	y0 := d.py(float64(lm.y0))
	y1 := d.py(float64(lm.y1))
	b := img.Bounds()
	if y0 < 0 {
		y0 = 0
	}
	if y1+lm.h > b.Dy() {
		y1 = b.Dy() - lm.h
	}
	if x1+lm.w > b.Dx() {
		x1 = b.Dx() - lm.w
	}
	if y1 < y0 || x1 <= x0 {
		return nil
	}

	// 阈值 0.55 是「同一品级、不同等级数字」之间的 NCC 下限（实测 0.572），
	// 跨品级只有 0.02，所以 0.55 刚好能在「不漏同品级」和「不串品级」之间切开。
	const thr = 0.55
	type hit struct {
		score float64
		x     int
	}
	var hits []hit
	buf := make([]float32, lm.w*lm.h)
	// 横向 2px 步长粗扫 + 邻域精修：单个窗口要算 w×h 次乘加，步长减半就省一半时间
	// （7 套模板时实测 4.3s/次 → 2.2s/次），精修只在过阈值的少数点上做，成本可忽略。
	for y := y0; y <= y1; y++ {
		for x := x0; x <= x1; x += 2 {
			d.windowGray(img, x, y, buf, lm.w, lm.h)
			if s := nccWith(buf, lm.gray, lm.norm); s >= thr {
				bestX, bestS := x, s
				for dx := -1; dx <= 1; dx++ {
					xx := x + dx
					if xx < x0 || xx > x1 {
						continue
					}
					d.windowGray(img, xx, y, buf, lm.w, lm.h)
					if ss := nccWith(buf, lm.gray, lm.norm); ss > bestS {
						bestX, bestS = xx, ss
					}
				}
				hits = append(hits, hit{score: bestS, x: bestX})
			}
		}
	}
	if len(hits) == 0 {
		return nil
	}
	// 非极大抑制：同一张卡会有一片相邻像素都过阈值，按分数从高到低、间距 ≥ 0.4 卡宽去重。
	minGap := int(mathMax(6, float64(d.cardsSpacing())*d.sx*0.4))
	var used = make([]bool, len(hits))
	var out []int
	for {
		best, bestScore := -1, thr
		for i := range hits {
			if used[i] {
				continue
			}
			if hits[i].score > bestScore {
				best, bestScore = i, hits[i].score
			}
		}
		if best < 0 {
			break
		}
		used[best] = true
		center := hits[best].x + lm.w/2
		cardLeft := center - lm.cx
		dup := false
		for _, a := range out {
			if absInt(a-cardLeft) < minGap {
				dup = true
				break
			}
		}
		if !dup {
			out = append(out, cardLeft)
		}
	}
	sort.Ints(out)
	return out
}

// phaseConsistent 只保留「同一相位（mod 卡距）里最多的那一组」锚点。
//
// 多套模板一起扫，误匹配会散落在任意相位上；真卡片永远落在同一个相位上。
// 这一步把离群点剔掉，否则一个假锚点就能把整屏偏移带偏。
func (d *dispatch) phaseConsistent(anchors []int) []int {
	spacing := float64(d.cardsSpacing()) * d.sx
	if spacing < 8 || len(anchors) < 3 || len(d.cards0) == 0 {
		return anchors
	}
	base := float64(d.px(float64(d.cards0[0][0])))
	tol := mathMax(3, 2*d.sx)
	phase := func(a int) float64 {
		v := math.Mod(float64(a)-base, spacing)
		if v > spacing/2 {
			v -= spacing
		}
		if v < -spacing/2 {
			v += spacing
		}
		return v
	}
	bestCount, bestSet := 0, []int(nil)
	for _, a := range anchors {
		v := phase(a)
		var set []int
		for _, b := range anchors {
			if math.Abs(phase(b)-v) <= tol {
				set = append(set, b)
			}
		}
		if len(set) > bestCount {
			bestCount, bestSet = len(set), set
		}
	}
	if bestCount >= 3 {
		return bestSet
	}
	return anchors
}

// windowGray 把 (x,y) 处 w×h 的窗口转成灰度写进 buf（复用缓冲，避免每个位置都分配）。
func (d *dispatch) windowGray(img *image.RGBA, x, y int, buf []float32, w, h int) {
	fast := img.Rect.Min.X == 0 && img.Rect.Min.Y == 0 && img.Stride > 0
	for j := 0; j < h; j++ {
		if fast {
			row := (y+j)*img.Stride
			for i := 0; i < w; i++ {
				p := row + (x+i)*4
				buf[j*w+i] = float32(int(img.Pix[p])+int(img.Pix[p+1])+int(img.Pix[p+2])) / 3
			}
			continue
		}
		for i := 0; i < w; i++ {
			r, g, b, _ := img.At(x+i, y+j).RGBA()
			buf[j*w+i] = float32(int(r>>8)+int(g>>8)+int(b>>8)) / 3
		}
	}
}

// nccWith 计算窗口灰度与模板的零均值归一化互相关（-1~1）。
func nccWith(buf, tpl []float32, tplNorm float64) float64 {
	n := len(buf)
	if n == 0 || tplNorm < 1e-6 || len(tpl) != n {
		return 0
	}
	sum := 0.0
	for _, v := range buf {
		sum += float64(v)
	}
	mean := sum / float64(n)
	num, den := 0.0, 0.0
	for i, v := range buf {
		dv := float64(v) - mean
		num += dv * float64(tpl[i])
		den += dv * dv
	}
	if den < 1e-6 {
		return 0
	}
	return num / (math.Sqrt(den) * tplNorm)
}

// landmarkMax 模板集上限：再多收益很小，扫描成本却线性上涨（每套都要扫一遍整条）。
const landmarkMax = 8

// harvestLandmarks 按卡片外观采集地标模板，返回新增套数。
//
// 先中间列（最左/最右会被「全部」「出发」压住一角），再往两边。
// 每套要过两道闸：纹理不能太平（太平的多半是空白或被 UI 盖住），且不能与已有模板几乎一样
// ——同一外观只留一套，否则 7 张同款会建出 7 套一样的模板，白慢 7 倍。
func (d *dispatch) harvestLandmarks(img *image.RGBA, cols []int) int {
	if len(cols) == 0 {
		cols = make([]int, len(d.p.Cards))
		for i := range cols {
			cols[i] = i
		}
	}
	order := make([]int, 0, len(cols))
	for _, ci := range []int{2, 3, 1, 4, 5, 0, 6} {
		for _, c := range cols {
			if c == ci {
				order = append(order, ci)
			}
		}
	}
	added := 0
	for _, ci := range order {
		if len(d.landmarks) >= landmarkMax {
			break
		}
		lm, ok := d.cutLandmark(img, ci)
		if !ok {
			continue
		}
		if d.landmarkDuplicate(lm) {
			continue
		}
		lm.src = ci
		d.landmarks = append(d.landmarks, lm)
		added++
		logf("%s: 新增地标模板 #%d（第 %d 列，%dx%d，中心偏移 %d）",
			delegationDispatchName, len(d.landmarks), ci+1, lm.w, lm.h, lm.cx)
	}
	return added
}

// cutLandmark 从第 ci 列裁一套地标模板：优先底部等级条，退左上角徽标。
func (d *dispatch) cutLandmark(img *image.RGBA, ci int) (landmark, bool) {
	if ci < 0 || ci >= len(d.p.Cards) || len(d.p.Cards[ci]) != 2 {
		return landmark{}, false
	}
	left := d.p.Cards[ci][0]
	// 底部「等级/经验数字条」：每张卡都有，未满级也能用，优先级最高。
	if lm, ok := d.cutLandmarkRect(img, left, 572, 596, 4, 98); ok {
		lm.y0, lm.y1 = 568, 604
		return lm, true
	}
	// 满级卡的「满」徽标：只在满级卡上出现，但底条被遮挡时可以顶上。
	if lm, ok := d.cutLandmarkRect(img, left, 423, 446, 2, 26); ok {
		lm.y0, lm.y1 = 418, 452
		return lm, true
	}
	return landmark{}, false
}

// cutLandmarkRect 从第 left 列的 (ref) 矩形裁一块灰度模板（零均值）。
func (d *dispatch) cutLandmarkRect(img *image.RGBA, left, y0, y1, dx0, dx1 int) (landmark, bool) {
	b := img.Bounds()
	r := image.Rect(
		d.px(float64(left+dx0)), d.py(float64(y0)),
		d.px(float64(left+dx1)), d.py(float64(y1)),
	).Intersect(b)
	if r.Dx() < 12 || r.Dy() < 10 {
		return landmark{}, false
	}
	w, h := r.Dx(), r.Dy()
	vals := make([]float32, w*h)
	sum := 0.0
	for y := 0; y < h; y++ {
		for x := 0; x < w; x++ {
			rr, gg, bb, _ := img.At(r.Min.X+x, r.Min.Y+y).RGBA()
			v := float64((int(rr>>8) + int(gg>>8) + int(bb>>8)) / 3)
			vals[y*w+x] = float32(v)
			sum += v
		}
	}
	mean := sum / float64(w*h)
	norm := 0.0
	for i := range vals {
		vals[i] -= float32(mean)
		norm += float64(vals[i]) * float64(vals[i])
	}
	// 太平的图（纯色/空白/被 UI 盖住）不像卡面元件，不建这套。
	if norm < 800 {
		return landmark{}, false
	}
	return landmark{
		gray: vals, w: w, h: h, norm: math.Sqrt(norm),
		dx: dx0,
		cx: (r.Min.X + w/2) - d.px(float64(left)),
	}, true
}

// landmarkDuplicate 判断这套模板是否与已有模板几乎一样（NCC ≥ 0.92）。
func (d *dispatch) landmarkDuplicate(lm landmark) bool {
	for i := range d.landmarks {
		o := &d.landmarks[i]
		if o.w != lm.w || o.h != lm.h {
			continue
		}
		// 0.55 而不是 0.92：同一品级换张卡，只有底条上的等级数字不同，整条 NCC 实测
		// 0.57~0.87。卡太死会把 7 张同品级的卡建成 7 套几乎一样的模板，扫描慢 7 倍。
		if nccWith(lm.gray, o.gray, o.norm) >= 0.55 {
			return true
		}
	}
	return false
}

// alignCards 用基准锚点算本屏横向偏移，并整体平移卡片网格；返回偏移（ref 像素）。
//
// 判定保守：锚点匹配数不足就沿用上一次的偏移，绝不在没把握时乱改——
// 改错比不改更糟，列号一错，后面点卡、拖卡、看战字全跟着错。
func (d *dispatch) alignCards(img *image.RGBA) int {
	if len(d.cards0) != len(d.p.Cards) {
		return d.shiftX
	}
	cur := d.detectCardAnchors(img)
	// 本屏锚点不够时，先怀疑「这一屏的品级没见过」。
	// 但补采前必须先把网格摆正——网格错着裁模板会把错位当成正确（裁出来的一段图案在每张卡上
	// 都能复现，检测结果自证无误，对齐算出来是 0 而不是真实位移，2026-12-08 单测抓到）。
	// 摆正的依据只能是「与品级无关」的橙徽标相位；连徽标都没有就老实退回基准、不补采。
	if len(cur) < 2 && len(d.landmarks) < landmarkMax {
		phase, phaseOK := d.badgePhase(img)
		if phaseOK {
			d.setCardShift(d.baseShift + phase)
			if added := d.harvestLandmarks(img, nil); added > 0 {
				if again := d.detectCardAnchors(img); len(again) > len(cur) {
					logf("%s: 补采 %d 套地标模板后，本屏锚点 %d → %d 个",
						delegationDispatchName, added, len(cur), len(again))
					cur = again
				}
			}
			if len(cur) < 2 {
				shift := d.baseShift + phase
				d.setCardShift(shift)
				logf("%s: 本屏没有可用地标模板，改按已选卡徽标对齐 %+dpx", delegationDispatchName, shift)
				return shift
			}
		} else {
			d.setCardShift(d.baseShift)
		}
	}
	if len(d.baseAnchors) < 2 || len(cur) < 2 {
		// 认不出本屏锚点就退回基准网格，而不是沿用上一屏的偏移：
		// 上一屏的偏移对这一屏毫无意义，退回基准至少和「复位后的第一屏」一致
		// （2026-12-07 run 2 沿用陈旧偏移，整屏列号错位，一个推荐都没认出）。
		d.setCardShift(d.baseShift)
		logf("%s: 卡片条对齐跳过（基准锚点 %d 个 / 本屏 %d 个），退回基准偏移 %+dpx",
			delegationDispatchName, len(d.baseAnchors), len(cur), d.baseShift)
		return d.baseShift
	}
	tol := int(mathMax(3, 3*d.sx))
	spacing := float64(d.cardsSpacing()) * d.sx
	maxDx := int(spacing * 0.55)
	if maxDx < 8 {
		maxDx = 8
	}
	// 计分用「残差越小分越高」而不是单纯计数：只用 in-tolerance 计数的话，
	// 真值 ±tol 范围内的所有 dx 同分，会被挑到偏 3px 的那一个。
	bestScore, bestHits, bestDx := -1, 0, d.shiftX
	for dx := -maxDx; dx <= maxDx; dx++ {
		score, hits := 0, 0
		for _, a := range d.baseAnchors {
			bestRes := tol + 1
			for _, s := range cur {
				if r := absInt(s - (a + dx)); r < bestRes {
					bestRes = r
				}
			}
			if bestRes <= tol {
				hits++
				score += tol + 1 - bestRes
			}
		}
		// 同分时优先贴近上一次的偏移，避免在相位边界上来回跳。
		if score > bestScore || (score == bestScore && absInt(dx-d.shiftX) < absInt(bestDx-d.shiftX)) {
			bestScore, bestHits, bestDx = score, hits, dx
		}
	}
	need := 2
	if len(d.baseAnchors) >= 3 {
		need = 3
	}
	if bestHits < need {
		d.setCardShift(d.baseShift)
		logf("%s: 卡片条对齐失败（最佳只匹配 %d 个锚点，需 %d），退回基准偏移 %+dpx",
			delegationDispatchName, bestHits, need, d.baseShift)
		return d.baseShift
	}
	shift := d.baseShift + iround(float64(bestDx)/d.sx)
	d.setCardShift(shift)
	logf("%s: 卡片条对齐：本屏相对基准偏移 %+dpx（锚点匹配 %d 个，得分 %d）",
		delegationDispatchName, shift, bestHits, bestScore)
	return shift
}

// captureCardBase 复位成功后记录基准锚点（此时卡片条在最左端，网格在标准位置）。
func (d *dispatch) captureCardBase(img *image.RGBA) {
	d.setCardShift(0)
	d.baseAnchors = nil
	if added := d.harvestLandmarks(img, nil); added == 0 && len(d.landmarks) == 0 {
		logf("%s: 没裁到任何地标模板（卡片条可能是空的），本局不做每屏对齐", delegationDispatchName)
		return
	}
	anchors := d.detectCardAnchors(img)
	if len(anchors) >= 3 {
		d.baseAnchors = anchors
		d.baseShift = d.anchorPhase(anchors)
		d.setCardShift(d.baseShift)
		logf("%s: 对齐基准锚点 %d 个：%v（%d 套模板，相位修正 %+dpx）",
			delegationDispatchName, len(anchors), anchors, len(d.landmarks), d.baseShift)
		return
	}
	logf("%s: 基准页只找到 %d 个锚点（需 3 个），本局不做每屏对齐", delegationDispatchName, len(anchors))
}

// anchorPhase 用锚点反推「这一屏相对标准网格」的相位（ref 像素）。
//
// 复位（点两次「全部」）偶尔差几十像素就到不了第一张；不把这点偏差算进去，
// 后面所有列都会稳定地偏同样的量，第一张卡永远匹配不到。
// anchors 是**卡左估计**（detectCardAnchors 已归一到卡左），所以这里直接和基准卡左比。
func (d *dispatch) anchorPhase(anchors []int) int {
	if len(anchors) == 0 || len(d.cards0) == 0 {
		return 0
	}
	spacing := float64(d.cardsSpacing()) * d.sx
	if spacing <= 0 {
		return 0
	}
	half := spacing / 2
	want := float64(d.px(float64(d.cards0[0][0])))
	ds := make([]float64, 0, len(anchors))
	for _, a := range anchors {
		v := math.Mod(float64(a)-want, spacing)
		if v > half {
			v -= spacing
		}
		if v < -half {
			v += spacing
		}
		ds = append(ds, v)
	}
	sort.Float64s(ds)
	return iround(ds[len(ds)/2] / d.sx)
}

// setCardShift 按「基准 + 偏移」重写卡片网格。
func (d *dispatch) setCardShift(shift int) {
	d.shiftX = shift
	for i := range d.cards0 {
		if len(d.cards0[i]) != 2 || len(d.p.Cards[i]) != 2 {
			continue
		}
		d.p.Cards[i][0] = d.cards0[i][0] + shift
		d.p.Cards[i][1] = d.cards0[i][1] + shift
	}
}

// stripSimilar 判断两张图的卡片条区域是不是几乎一样（拖动到底时画面不再变化）。
func (d *dispatch) stripSimilar(a, b *image.RGBA) bool {
	if a == nil || b == nil {
		return true
	}
	r, ok := d.stripRect(a)
	if !ok {
		return true
	}
	diff, n := 0, 0
	for y := r.Min.Y; y < r.Max.Y; y += 6 {
		for x := r.Min.X; x < r.Max.X; x += 6 {
			if x >= b.Bounds().Dx() || y >= b.Bounds().Dy() {
				continue
			}
			ar, ag, ab, _ := a.At(x, y).RGBA()
			br, bg, bb, _ := b.At(x, y).RGBA()
			dr := int(ar>>8) - int(br>>8)
			dg := int(ag>>8) - int(bg>>8)
			db := int(ab>>8) - int(bb>>8)
			if dr*dr+dg*dg+db*db > 900 {
				diff++
			}
			n++
		}
	}
	if n == 0 {
		return true
	}
	return float64(diff)/float64(n) < 0.04
}

// settle 复位 + 重新判读已选状态。
func (d *dispatch) settle(ctx *maa.Context) (*image.RGBA, []bool) {
	if img := d.scrollStripToStart(ctx); img != nil {
		// 复位到第一张后把这一屏的卡片边框锚点记成基准，后面每翻一屏都拿它对齐。
		d.captureCardBase(img)
		return img, d.selFlags(img)
	}
	return nil, nil
}

// replaceFromRight 逐一替换出战式神，直到达成率 >=100%。
//
// 规则（2026-12-01 用户指定，后续修正过一次）：
//   - 出战位**从第 5 位往第 1 位**换（最右边先换）；
//   - 每次用卡片条里**最左边一张未出战**的式神拖上去（从左往右挑卡）；
//   - 复位只在进替换前做**一次**，中途不再反复复位（连拖会打断卡片条的动画，也白等）；
//   - 每换一次读一次达成率，一旦达标立刻停手（少换一个人就少一分翻车风险）。
//
// 最多换「出战位数」次：换完所有位还不达标就走勾选框分支，避免同一个式神被
// 反复拖进拖出而死循环（被换下来的式神会回到卡池、重新变成未出战）。
func (d *dispatch) replaceFromRight(ctx *maa.Context, img *image.RGBA, sel []bool) (*image.RGBA, []bool) {
	maxSlots := len(d.p.Slots)
	// 进替换阶段前复位一次，把列号和第一屏对齐；之后靠每轮重新截图来判读。
	if img2, sel2 := d.settle(ctx); img2 != nil {
		img, sel = img2, sel2
	}
	for slot := maxSlots - 1; slot >= 0; slot-- {
		col := d.leftmostFree(ctx, img, sel)
		if col < 0 {
			logf("%s: 卡片条里已经没有未出战的式神了，停止替换", delegationDispatchName)
			break
		}
		fromX, fromY := d.cardCenterRef(col)
		toX, toY := d.slotCenter(slot)
		logf("%s: 替换第 %d 位：把第 %d 列（最左未出战）的式神拖到出战位", delegationDispatchName, slot+1, col+1)
		before := d.slotSig(img, slot)
		dropped := false
		for attempt := 0; attempt < 3; attempt++ {
			dx, dy := 0, 0
			if attempt == 1 {
				dy = 14 // 落点偏上/落空时往下压一点
			} else if attempt == 2 {
				dy = -12
			}
			if !d.dragRef(fromX, fromY, toX+dx, toY+dy, false) {
				logf("%s: 拖拽失败（窗口句柄 %d / 客户区 %dx%d）", delegationDispatchName, d.hwnd, d.cw, d.ch)
				break
			}
			time.Sleep(1100 * time.Millisecond)
			next, err := grabScreen(ctx)
			if err != nil {
				break
			}
			img = next
			sel = d.selFlags(img)
			if d.slotChanged(img, slot, before) {
				dropped = true
				break
			}
			logf("%s:   第 %d 位没换进去（落点 %d,%d），调整落点重试", delegationDispatchName, slot+1, toX+dx, toY+dy)
		}
		if !dropped {
			logf("%s:   第 %d 位三次都没换进去，跳过这一位", delegationDispatchName, slot+1)
		}
		if n := d.filledCount(img); n < maxSlots {
			logf("%s: 替换后出战位只剩 %d/%d，拖拽可能把式神拖出了队伍", delegationDispatchName, n, maxSlots)
		}
		text, enough := d.readRate(ctx, img)
		logf("%s:   第 %d 位替换后达成率 %q（达标=%v）", delegationDispatchName, slot+1, text, enough)
		if enough {
			return img, sel
		}
	}
	return img, sel
}

// slotSig 取某个出战位画面的 4×4 颜色指纹，用于判断「拖拽有没有真的换进去」。
//
// 为什么需要：只靠达成率变化判断不可靠 —— 换上去的式神可能让达成率原地不动
// （2026-12-04 run 6 第 1、2 位就是这样被误判成「换过了」）。直接看出战位画面变没变最准。
func (d *dispatch) slotSig(img *image.RGBA, slot int) []float64 {
	if slot < 0 || slot >= len(d.p.Slots) {
		return nil
	}
	s := d.p.Slots[slot]
	cx, cy := d.px(float64(s[0])), d.py(float64(s[1]))
	half := int(44 * d.sx)
	if half < 20 {
		half = 20
	}
	b := img.Bounds()
	const n = 4
	step := 2 * half / n
	out := make([]float64, 0, n*n*3)
	for gy := 0; gy < n; gy++ {
		for gx := 0; gx < n; gx++ {
			x0 := cx - half + gx*step
			y0 := cy - half + gy*step
			var sr, sg, sb, cnt float64
			for y := y0; y < y0+step; y++ {
				for x := x0; x < x0+step; x++ {
					if x < b.Min.X || y < b.Min.Y || x >= b.Max.X || y >= b.Max.Y {
						continue
					}
					r, g, bl, _ := img.At(x, y).RGBA()
					sr += float64(r >> 8)
					sg += float64(g >> 8)
					sb += float64(bl >> 8)
					cnt++
				}
			}
			if cnt == 0 {
				cnt = 1
			}
			out = append(out, sr/cnt, sg/cnt, sb/cnt)
		}
	}
	return out
}

// slotChanged 出战位画面是否变化（平均每通道差值 > 9 认为换了人）。
func (d *dispatch) slotChanged(img *image.RGBA, slot int, before []float64) bool {
	after := d.slotSig(img, slot)
	if len(before) == 0 || len(after) != len(before) {
		return false
	}
	sum := 0.0
	for i := range before {
		sum += mathAbs(after[i] - before[i])
	}
	diff := sum / float64(len(before))
	if diff <= 9 {
		logf("%s: 出战位画面几乎没变（差 %.1f），判为没换进去", delegationDispatchName, diff)
		return false
	}
	return true
}

func mathAbs(v float64) float64 {
	if v < 0 {
		return -v
	}
	return v
}

// leftmostFree 找当前屏最左边一张「未出战」的卡；整屏都出战了就翻页继续找。
// 翻页会改变屏幕内容，所以返回的列号只对**翻页后的那一屏**有效——调用方随后就拖，不会错位。
func (d *dispatch) leftmostFree(ctx *maa.Context, img *image.RGBA, sel []bool) int {
	if col := firstFalse(sel); col >= 0 {
		return col
	}
	for page := 1; page < d.p.MaxPages; page++ {
		next, moved := d.pageLeft(ctx, img)
		if next == nil || !moved {
			return -1
		}
		img = next
		d.alignCards(img)
		if col := firstFalse(d.selFlags(img)); col >= 0 {
			logf("%s: 当前屏已全出战，翻到第 %d 屏找未出战的卡", delegationDispatchName, page+1)
			return col
		}
	}
	return -1
}

// ───────────────────────── 识别 ─────────────────────────

// readRate 读顶部对话框里的达成率文字。
func (d *dispatch) readRate(ctx *maa.Context, img *image.RGBA) (string, bool) {
	roi := d.refRect(d.p.RateROI)
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{ROI: maa.NewTargetRect(roi), Threshold: 0.3},
		img,
	)
	if err != nil || detail == nil || detail.Results == nil {
		return "", false
	}
	var sb strings.Builder
	for _, res := range detail.Results.All {
		if ocr, ok := res.AsOCR(); ok && ocr != nil {
			sb.WriteString(ocr.Text)
		}
	}
	text := strings.TrimSpace(sb.String())
	return text, rateEnough(text)
}

var reDigits = regexp.MustCompile(`\d+`)

// rateEnough 判断达成率文案是否「>=100%」。
// 满员后气泡只有两种形态：达标「达成率>=100%」/ 未达标「达成率80%~90%」这类区间，
// 所以规则很简单：只有一个数字且是 100 → 达标；出现两个数字（区间）→ 未达标。
func rateEnough(text string) bool {
	t := strings.ReplaceAll(text, "≥", ">=")
	t = strings.ReplaceAll(t, "＞", ">")
	t = strings.ReplaceAll(t, "１００", "100")
	if t == "" {
		return false
	}
	if strings.Contains(t, ">=100") || strings.Contains(t, ">100") {
		return true
	}
	nums := reDigits.FindAllString(t, -1)
	if len(nums) == 1 && nums[0] == "100" && strings.Contains(t, "%") {
		return true
	}
	return false
}

// selFlags 逐列判断卡片是否已选（看底部的橙色「战」字徽标）。
// 实测橙像素数：选中 ≥600，未选中 ≤190，取 300 做阈值非常干净。
// selFlags 判断卡片条上每一列是否已被选中出战。
//
// 判据是「战」字徽标的**底色**：UI 固定橙 (250,118,38)，实测选中卡约 130~200 像素、
// 未选中恒为 0，干净可分。
//
// 不能用宽泛的「橙红像素计数」：那是老做法（选中 ≥615 / 未选 ≤185），换个黄橙色和服
// 就整段失真——实测「以鱼为礼」选人页第 5 张卡未选中就有 410 个橙红像素，
// 直接被读成「当前已选 1 人」，后续填充全部错位（2026-12-01）。
func (d *dispatch) selFlags(img *image.RGBA) []bool {
	out := make([]bool, len(d.p.Cards))
	y0 := d.py(float64(d.p.BadgeY[0]))
	y1 := d.py(float64(d.p.BadgeY[1]))
	b := img.Bounds()
	for i, c := range d.p.Cards {
		if len(c) != 2 {
			continue
		}
		// 徽标贴在卡片右侧：从「卡片左 + BadgeDX」量到卡片右边界。
		x0 := d.px(float64(c[0] + d.p.BadgeDX))
		x1 := d.px(float64(c[1]))
		if x0 < 0 {
			x0 = 0
		}
		if x1 > b.Dx() {
			x1 = b.Dx()
		}
		if y0 < 0 {
			y0 = 0
		}
		if y1 > b.Dy() {
			y1 = b.Dy()
		}
		if x1 <= x0 || y1 <= y0 {
			continue
		}
		n := 0
		for y := y0; y < y1; y++ {
			for x := x0; x < x1; x++ {
				r, g, bl, _ := img.At(x, y).RGBA()
				if isSelectedBadge(int(r>>8), int(g>>8), int(bl>>8)) {
					n++
				}
			}
		}
		out[i] = n >= badgeMinPixels
	}
	return out
}

// badgeMinPixels 判为「已选中」的最少徽标底色像素。未选中实测恒为 0，选中 130+，取 40 留余量。
const badgeMinPixels = 40

// badgePhase 用已选卡的橙色「战」字徽标反推卡片相位（截图 px，相对基准网格）。
//
// 为什么需要它：地标模板全是「按品级配色」的，翻页撞到没见过的品级时一个锚点都没有，
// 这时若用基准网格直接裁模板，会把「错位 40px」当成正确（裁出来的一段图案在每张卡上
// 都能复现，检测结果自证正确，对齐算出来是 0 而不是 40 —— 2026-12-08 单测抓到的坑）。
// 已选卡的橙徽标底色固定 (250,118,38)、相对卡左的位置固定，是唯一与品级无关的地标。
//
// 返回相位（ref 像素，可直接加到 baseShift 上）与是否可信（≥2 张已选卡命中）。
func (d *dispatch) badgePhase(img *image.RGBA) (int, bool) {
	strip, ok := d.stripRect(img)
	if !ok {
		return 0, false
	}
	spacing := float64(d.cardsSpacing()) * d.sx
	if spacing < 8 {
		return 0, false
	}
	b := img.Bounds()
	x0, x1 := strip.Min.X, strip.Max.X
	if x1 > b.Dx() {
		x1 = b.Dx()
	}
	badgeY := d.p.BadgeY
	if len(badgeY) != 2 {
		badgeY = []int{495, 550}
	}
	badgeDX := d.p.BadgeDX
	if badgeDX <= 0 {
		badgeDX = 40
	}
	y0 := d.py(float64(badgeY[0]))
	y1 := d.py(float64(badgeY[1]))
	if y0 < 0 {
		y0 = 0
	}
	if y1 > b.Dy() {
		y1 = b.Dy()
	}
	if x1 <= x0 || y1 <= y0 {
		return 0, false
	}
	// 一维橙色剖面（每列的徽标底色像素数）
	prof := make([]int, x1-x0)
	fast := img.Rect.Min.X == 0 && img.Rect.Min.Y == 0 && img.Stride > 0
	for y := y0; y < y1; y++ {
		for x := x0; x < x1; x++ {
			var r, g, bl int
			if fast {
				p := y*img.Stride + x*4
				r, g, bl = int(img.Pix[p]), int(img.Pix[p+1]), int(img.Pix[p+2])
			} else {
				rr, gg, bb, _ := img.At(x, y).RGBA()
				r, g, bl = int(rr>>8), int(gg>>8), int(bb>>8)
			}
			if isSelectedBadge(r, g, bl) {
				prof[x-x0]++
			}
		}
	}
	// 前缀和，O(1) 取任意窗口的橙色总量
	pre := make([]int, len(prof)+1)
	for i, v := range prof {
		pre[i+1] = pre[i] + v
	}
	sumRange := func(a, bb int) int {
		if a < 0 {
			a = 0
		}
		if bb > len(prof) {
			bb = len(prof)
		}
		if bb <= a {
			return 0
		}
		return pre[bb] - pre[a]
	}
	// 用「橙色段的起点」投票定相位，不用「窗口总量过阈值」：
	// 窗口放宽到半个卡距时，±30px 的错位也能把徽标框进去，所有相位同分，
	// 实测会选到偏离 50px 的那一档（2026-12-08 单测）。段起点只与卡片实际位置有关。
	runW := iround(12 * d.sx)
	if runW < 8 {
		runW = 8
	}
	const badgeHitPixels = 60
	var starts []int
	prevHit := false
	for i := 0; i+runW <= len(prof); i++ {
		hit := sumRange(i, i+runW) >= badgeHitPixels
		if hit && !prevHit {
			starts = append(starts, i)
		}
		prevHit = hit
	}
	if len(starts) == 0 {
		return 0, false
	}
	// 徽标橙色块起点相对卡左的偏移（实测徽标占卡左 +25~+95，取中值附近）。
	const badgeStartDX = 45.0
	spacingRef := float64(d.cardsSpacing())
	type vote struct {
		phase int
		n     int
	}
	var votes []vote
	for _, st := range starts {
		cardLeft := float64(st+x0-d.ox)/d.sx - badgeStartDX
		v := math.Mod(cardLeft-float64(d.cards0[0][0]), spacingRef)
		if v > spacingRef/2 {
			v -= spacingRef
		}
		if v < -spacingRef/2 {
			v += spacingRef
		}
		p := iround(v)
		found := false
		for i := range votes {
			if absInt(votes[i].phase-p) <= 5 {
				votes[i].n++
				found = true
				break
			}
		}
		if !found {
			votes = append(votes, vote{p, 1})
		}
	}
	best := votes[0]
	for _, v := range votes[1:] {
		if v.n > best.n {
			best = v
		}
	}
	if best.n < 2 {
		return 0, false
	}
	return best.phase, true
}

// isSelectedBadge 「战」字徽标底色 (250,118,38) 的判定。
// 容差收得窄是故意的：人物立绘里的橙色 G/B 普遍偏高（实测 (163,139,87)、(193,161,88)），
// 只要放宽就会把黄橙系式神误判成已选中。
func isSelectedBadge(r, g, b int) bool {
	return absInt(r-250) < 18 && absInt(g-118) < 20 && absInt(b-38) < 22
}

func absInt(v int) int {
	if v < 0 {
		return -v
	}
	return v
}

// findAdvisorColumn 在未选中的卡片里找推荐式神，返回列下标与名字。
//
// **列在外层、名字在内层**：这样返回的永远是「最靠左的那张推荐卡」，
// 满足「从左往右依次点」的选人顺序（2026-12-01 用户指定流程）。
// 名字在外层的话会先按名单顺序找，点出来的顺序是乱的。
//
// 逐列裁切匹配，不用「整条匹配再吸附列」：达摩这类模板特征点少（实测 16 点），
// 单应矩阵会退化成把整条卡片条框住，框中心落不到任何一张卡上。
func (d *dispatch) findAdvisorColumn(ctx *maa.Context, img *image.RGBA, sel []bool) (int, string) {
	type tgt struct {
		name string
		tpls []string
	}
	var tgts []tgt
	for _, name := range d.p.Advisors {
		if tpls := d.templatesFor(name); len(tpls) > 0 {
			tgts = append(tgts, tgt{name: name, tpls: tpls})
		}
	}
	if len(tgts) == 0 {
		return -1, ""
	}
	bestPoints, bestCol, bestName := 0, -1, ""
	if d.p.MatchMode != "card" {
		for _, t := range tgts {
			if col, points, ok := d.matchColumn(ctx, img, pickTarget{label: t.name, templates: t.tpls}); ok && col >= 0 && (col >= len(sel) || !sel[col]) {
				if points < d.p.AdvisorMinPoints {
					logf("%s: 推荐式神 %s 仅 %d 点（阈值 %d），判为误匹配",
						delegationDispatchName, t.name, points, d.p.AdvisorMinPoints)
					continue
				}
				logf("%s: 推荐式神 %s 命中 %d 点，落在第 %d 列", delegationDispatchName, t.name, points, col+1)
				return col, t.name
			}
		}
		return -1, ""
	}
	for col := range d.p.Cards {
		if col < len(sel) && sel[col] {
			continue // 已经选过
		}
		for _, t := range tgts {
			points, ok := d.matchCardAt(ctx, img, col, t.tpls, d.p.AdvisorMinPoints)
			if points > bestPoints {
				bestPoints, bestCol, bestName = points, col, t.name
			}
			if !ok {
				continue
			}
			logf("%s: 推荐式神 %s 命中 %d 点，落在第 %d 列", delegationDispatchName, t.name, points, col+1)
			return col, t.name
		}
	}
	// 整屏都没命中时把最高分打出来：这是排查「推荐式神明明在却点不到」的唯一线索，
	// 之前不打日志只能靠猜（2026-12-04 第一张座敷童子就是这样被漏掉的）。
	if bestPoints > 0 {
		logf("%s: 本屏推荐匹配最高 %s@第%d列 仅 %d 点（阈值 %d），不点",
			delegationDispatchName, bestName, bestCol+1, bestPoints, d.p.AdvisorMinPoints)
	}
	return -1, ""
}

// ocrAdvisors 读右上角「推荐式神」那一排名字（4 个头像底下的横排文字）。
//
// 只保留模板库里有半身像的名字：OCR 偶尔会把旁边的「描述/推荐」标签也读进来，
// 不校验会往名单里塞垃圾，后面逐列匹配白跑几十次 FeatureMatch。
func (d *dispatch) ocrAdvisors(ctx *maa.Context, img *image.RGBA) []string {
	roi := d.refRect(d.p.AdvisorROI)
	crop := toRGBA(img, image.Rect(roi.X(), roi.Y(), roi.X()+roi.Width(), roi.Y()+roi.Height()).Intersect(img.Bounds()))
	if crop.Bounds().Empty() {
		return nil
	}
	// 推荐名字只有 15px 高，原尺寸 OCR 经常一个都认不出；放 2 倍再识别。
	big := reencode(resizeBilinear(crop, crop.Bounds().Dx()*2, crop.Bounds().Dy()*2))
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{
			ROI:       maa.NewTargetRect(maa.Rect{0, 0, big.Bounds().Dx(), big.Bounds().Dy()}),
			Threshold: 0.25,
			OrderBy:   maa.OCROrderByHorizontal,
		},
		big,
	)
	if err != nil || detail == nil || detail.Results == nil {
		return nil
	}
	var raw []string
	out := make([]string, 0, 4)
	seen := map[string]bool{}
	var known map[string]struct{}
	for _, res := range detail.Results.All {
		ocr, ok := res.AsOCR()
		if !ok || ocr == nil {
			continue
		}
		name := strings.TrimSpace(ocr.Text)
		raw = append(raw, name)
		for _, cand := range d.advisorCandidates(name, func() map[string]struct{} {
			if known == nil {
				known = knownBustNames(d.p.BustIndex)
			}
			return known
		}) {
			if seen[cand] {
				continue
			}
			seen[cand] = true
			out = append(out, cand)
		}
	}
	if len(out) == 0 && len(raw) > 0 {
		logf("%s: 推荐名字 OCR 读到 %s，但都不在模板库里", delegationDispatchName, strings.Join(raw, "、"))
	}
	return out
}

// advisorCandidates 把一段 OCR 文本拆成「模板库里确实有的式神名」。
//
// 先按单条名字试；单条过长或查不到模板时，用半身像库的名字做一次最省段数的分词
// （segmentNames，允许「同长度差一个字」的模糊匹配），把连写的多个名字还原出来。
func (d *dispatch) advisorCandidates(raw string, known func() map[string]struct{}) []string {
	clean := strings.ReplaceAll(strings.TrimSpace(strings.TrimSuffix(strings.TrimSpace(raw), "式神")), " ", "")
	if clean == "" {
		return nil
	}
	if n := len([]rune(clean)); n >= 2 && n <= 6 && len(d.templatesFor(clean)) > 0 {
		return []string{clean}
	}
	segs, ok := segmentNames(clean, known(), 6)
	if !ok {
		return nil
	}
	out := make([]string, 0, len(segs))
	for _, seg := range segs {
		if len([]rune(seg)) < 2 || len(d.templatesFor(seg)) == 0 {
			continue
		}
		out = append(out, seg)
	}
	return out
}

// hasSoul 判断玩家的式神里有没有这个人（在卡片条里按半身像找一次）。
func (d *dispatch) hasSoul(ctx *maa.Context, img *image.RGBA, name string) bool {
	tpls := d.templatesFor(name)
	if len(tpls) == 0 {
		logf("%s: 没有 %s 的半身像模板，跳过拥有性检查", delegationDispatchName, name)
		return true
	}
	_, points, ok := d.matchColumn(ctx, img, pickTarget{label: name, templates: tpls})
	if ok {
		logf("%s: 卡片条里找到 %s（%d 点）", delegationDispatchName, name, points)
	}
	return ok
}

// countRequireSoul 按用户指定流程判定「有没有 RequireSoul」：
//   点「全部」展开筛选 → 点「R」只留 R 品阶 → 逐屏 FeatureMatch 数有几只 →
//   再点两次「全部」恢复成完整卡池（同时把卡片条拉回最左）。
//
// 返回 (数量, 检查是否成功完成)。失败（模板缺失/筛选点击失败）时 ok=false，
// 调用方按「没有」处理，宁可跳过也别带着错误状态往下走。
func (d *dispatch) countRequireSoul(ctx *maa.Context, img *image.RGBA, name string) (int, bool) {
	tpls := d.templatesFor(name)
	if len(tpls) == 0 {
		logf("%s: 没有 %s 的半身像模板，无法检查拥有性", delegationDispatchName, name)
		return 0, false
	}
	d.requiredSoulTpls = tpls

	// 1) 点「全部」展开筛选菜单，再点「R」筛成 R 品阶。
	d.tapRef(ctx, d.p.FilterAll)
	time.Sleep(time.Duration(d.p.ResetGapMS) * time.Millisecond)
	if len(d.p.FilterR) == 2 {
		d.tapRef(ctx, d.p.FilterR)
	} else {
		// 兼容旧配置：filter_r 缺失时按「全部按钮正上方约 30px」兜底（实测弧形菜单里 R 在左上）。
		d.tapRef(ctx, []int{d.p.FilterAll[0] + 150, d.p.FilterAll[1] - 280})
	}
	time.Sleep(900 * time.Millisecond)
	filtered, err := grabScreen(ctx)
	if err != nil {
		return 0, false
	}
	img = filtered
	// 筛选后卡片条会从第一张重新开始，地标基准要重采（旧锚点是全品阶卡池的）。
	d.baseAnchors = nil
	d.landmarks = nil
	d.captureCardBase(img)

	count := 0
	seenPages := 0
	maxPages := d.p.MaxPages
	if maxPages <= 0 {
		maxPages = 6
	}
	for page := 0; page < maxPages; page++ {
		seenPages++
		skip := make([]bool, len(d.p.Cards))
		// 同一屏可能有多只 RequireSoul：逐列找，找到就标记跳过，继续找下一只。
		for col := range d.p.Cards {
			if col < len(skip) && skip[col] {
				continue
			}
			points, ok := d.matchCardAt(ctx, img, col, tpls, d.p.AdvisorMinPoints)
			if !ok {
				continue
			}
			count++
			logf("%s: R 筛选第 %d 屏找到 %s 第 %d 只（%d 点，第 %d 列）",
				delegationDispatchName, page+1, name, count, points, col+1)
			skip[col] = true
			if count >= len(d.p.Slots) {
				break // 最多也就上 5 只，够数了
			}
		}
		if count >= len(d.p.Slots) {
			break
		}
		if page == maxPages-1 {
			break
		}
		next, moved := d.pageLeft(ctx, img)
		if next == nil {
			break
		}
		img = next
		d.alignCards(img)
		if !moved {
			break
		}
	}
	logf("%s: R 品阶共扫 %d 屏，找到 %s ×%d", delegationDispatchName, seenPages, name, count)

	// 3) 恢复「全部」：点两次（展开→收起），既清掉 R 筛选又把卡片条拉回最左。
	d.scrollStripToStart(ctx)
	// 恢复后地标基准再采一次，避免把 R 卡的地模板带到全品阶卡池。
	d.baseAnchors = nil
	d.landmarks = nil
	return count, true
}

// fillRequiredSoul 把 RequireSoul 全部点满员（优先于推荐式神）。
// 用检查阶段缓存的模板，从最左列开始逐列找，找到就点、验证出战位数是否增加。
func (d *dispatch) fillRequiredSoul(ctx *maa.Context, img *image.RGBA, sel []bool) (int, *image.RGBA, []bool) {
	maxSlots := len(d.p.Slots)
	filled := d.filledCount(img)
	if d.p.DryRun {
		return filled, img, sel
	}
	tried := make([]bool, len(d.p.Cards))
	for round := 0; round < maxSlots*4 && filled < maxSlots; round++ {
		skip := mergeFlags(sel, tried)
		col, points := -1, 0
		for ci := range d.p.Cards {
			if ci < len(skip) && skip[ci] {
				continue
			}
			if p, ok := d.matchCardAt(ctx, img, ci, d.requiredSoulTpls, d.p.AdvisorMinPoints); ok && p > points {
				col, points = ci, p
			}
		}
		if col < 0 {
			// 本屏没有 → 翻一屏继续（筛选已恢复成全部，这里按全品阶扫）
			next, moved := d.pageLeft(ctx, img)
			if next == nil || !moved {
				break
			}
			img = next
			d.alignCards(img)
			sel = d.selFlags(img)
			tried = make([]bool, len(d.p.Cards))
			continue
		}
		cx, cy := d.cardCenter(col)
		logf("%s: 优先点选 %s（%d 点，第 %d 列 @%d,%d）",
			delegationDispatchName, d.p.RequireSoul, points, col+1, cx, cy)
		tap(ctx, int32(cx), int32(cy))
		time.Sleep(700 * time.Millisecond)
		next, err := grabScreen(ctx)
		if err != nil {
			break
		}
		img = next
		sel = d.selFlags(img)
		if now := d.filledCount(img); now > filled {
			filled = now
			logf("%s:   已选 %d/%d", delegationDispatchName, filled, maxSlots)
		} else {
			tried[col] = true
			logf("%s:   第 %d 列点了没增加出战数，跳过", delegationDispatchName, col+1)
		}
	}
	return filled, img, sel
}

// findBlinkColumn 用「边框闪烁」找推荐式神：游戏会给推荐卡描一圈呼吸发光的边。
// 返回第一个「在闪烁且还没被选中」的列。
func (d *dispatch) findBlinkColumn(ctx *maa.Context, sel []bool) (int, string) {
	blink := d.blinkFlags(ctx)
	if blink == nil {
		return -1, ""
	}
	for i, b := range blink {
		if !b || (i < len(sel) && sel[i]) {
			continue
		}
		return i, fmt.Sprintf("闪烁卡%d", i+1)
	}
	return -1, ""
}

// blinkFlags 连拍若干帧，逐列判断边框是否在闪烁。
//
// 判据同 flicker.go：取卡片左右竖边的亮度中位数，看它在帧与帧之间的最大跳变。
// 游戏用「呼吸发光的边框」标推荐，实测跳变 28~33，卡面动画只有 5~8。
func (d *dispatch) blinkFlags(ctx *maa.Context) []bool {
	frames := make([]*image.RGBA, 0, d.p.Frames)
	for i := 0; i < d.p.Frames; i++ {
		f, err := grabScreen(ctx)
		if err != nil {
			logf("%s: 闪烁采样第 %d 帧失败: %v", delegationDispatchName, i, err)
			return nil
		}
		frames = append(frames, f)
		if i < d.p.Frames-1 {
			time.Sleep(time.Duration(d.p.FrameMs) * time.Millisecond)
		}
	}
	if len(frames) < 4 {
		return nil
	}
	y0 := d.py(float64(d.p.StripROI[1]) + 25)
	y1 := d.py(float64(d.p.StripROI[1]+d.p.StripROI[3]) - 25)
	out := make([]bool, len(d.p.Cards))
	for ci, c := range d.p.Cards {
		peak := 0.0
		for _, ex := range []int{c[0], c[1] - 1} {
			for off := -3; off <= 3; off++ {
				x := d.px(float64(ex)) + off
				vals := make([]float64, len(frames))
				for i, f := range frames {
					vals[i] = columnMedianLuma(f, x, y0, y1)
				}
				for i := 0; i+2 < len(vals); i++ {
					if dd := mathAbs(vals[i+2] - vals[i]); dd > peak {
						peak = dd
					}
				}
			}
		}
		out[ci] = peak >= d.p.BlinkThreshold
		if out[ci] {
			logf("%s: 第 %d 列闪烁（跳变 %.1f ≥ %.0f）", delegationDispatchName, ci+1, peak, d.p.BlinkThreshold)
		}
	}
	return out
}

// matchCardAt 只把第 col 列那块画面拿去匹配（带 2px 余量）。
// minPoints 由调用方给：推荐式神用更高的 AdvisorMinPoints，避免颜色相近的无关卡误判。
func (d *dispatch) matchCardAt(ctx *maa.Context, img *image.RGBA, col int, tpls []string, minPoints int) (int, bool) {
	if col < 0 || col >= len(d.p.Cards) {
		return 0, false
	}
	c := d.p.Cards[col]
	strip := d.p.StripROI
	r := image.Rect(
		d.px(float64(c[0])-2), d.py(float64(strip[1])),
		d.px(float64(c[1])+2), d.py(float64(strip[1]+strip[3])),
	).Intersect(img.Bounds())
	if r.Empty() {
		return 0, false
	}
	crop := toRGBA(img, r)
	big := reencode(resizeBilinear(crop, crop.Bounds().Dx()*d.p.Up, crop.Bounds().Dy()*d.p.Up))
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeFeatureMatch,
		maa.FeatureMatchParam{
			ROI:      maa.NewTargetRect(maa.Rect{0, 0, big.Bounds().Dx(), big.Bounds().Dy()}),
			Template: maa.StringList(tpls),
			Count:    minPoints,
			Ratio:    d.p.Ratio,
			Detector: maa.FeatureMatchMethodSIFT,
		},
		big,
	)
	if err != nil || detail == nil || detail.Results == nil || detail.Results.Best == nil {
		return 0, false
	}
	fm, ok := detail.Results.Best.AsFeatureMatch()
	if !ok || fm == nil {
		return 0, false
	}
	// 即使没到阈值也把点数返回：上层要拿它判断「到底差多少」，这是定位误判/漏判的关键数据。
	if !detail.Hit || fm.Count < minPoints {
		return fm.Count, false
	}
	return fm.Count, true
}

// matchColumn 把整条卡片条放大后做一次特征匹配，再把匹配框吸附到某一列。
func (d *dispatch) matchColumn(ctx *maa.Context, img *image.RGBA, tgt pickTarget) (int, int, bool) {
	strip, ok := d.stripRect(img)
	if !ok {
		return -1, 0, false
	}
	crop := toRGBA(img, strip)
	// 必须 reencode：直接传「自己 resize 出来的内存图」给 FeatureMatch 会一个特征点都算不出来
	// （同一张图存成 PNG 再读回来就正常，2026-12-01 已踩过一次）。
	big := reencode(resizeBilinear(crop, crop.Bounds().Dx()*d.p.Up, crop.Bounds().Dy()*d.p.Up))
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeFeatureMatch,
		maa.FeatureMatchParam{
			ROI:      maa.NewTargetRect(maa.Rect{0, 0, big.Bounds().Dx(), big.Bounds().Dy()}),
			Template: maa.StringList(tgt.templates),
			Count:    d.p.MinPoints,
			Ratio:    d.p.Ratio,
			Detector: maa.FeatureMatchMethodSIFT,
		},
		big,
	)
	if err != nil {
		logf("%s: 特征匹配报错 %s: %v", delegationDispatchName, tgt.label, err)
		return -1, 0, false
	}
	if detail == nil || detail.Results == nil || detail.Results.Best == nil {
		logf("%s: 特征匹配无结果 %s", delegationDispatchName, tgt.label)
		return -1, 0, false
	}
	fm, okFM := detail.Results.Best.AsFeatureMatch()
	if !okFM || fm == nil {
		logf("%s: 特征匹配结果类型异常 %s", delegationDispatchName, tgt.label)
		return -1, 0, false
	}
	logf("%s: %s 匹配 %d 点（阈值 %d，hit=%v）框 %d,%d %dx%d", delegationDispatchName,
		tgt.label, fm.Count, d.p.MinPoints, detail.Hit, fm.Box.X(), fm.Box.Y(), fm.Box.Width(), fm.Box.Height())
	if !detail.Hit || fm.Count < d.p.MinPoints {
		return -1, 0, false
	}
	// 放大图坐标 → 卡片条坐标 → 整图坐标
	bx0 := float64(fm.Box.X()) / float64(d.p.Up)
	bx1 := float64(fm.Box.X()+fm.Box.Width()) / float64(d.p.Up)
	abs0 := bx0 + float64(strip.Min.X)
	abs1 := bx1 + float64(strip.Min.X)
	col := d.snapColumn(abs0, abs1)
	if col < 0 {
		return -1, 0, false
	}
	return col, fm.Count, true
}

// snapColumn 取「与匹配框重叠最多」的那一列。
func (d *dispatch) snapColumn(x0, x1 float64) int {
	if x1 <= x0 {
		return -1
	}
	best, bestOv := -1, 0.0
	for i, c := range d.p.Cards {
		if len(c) != 2 {
			continue
		}
		lo := mathMax(x0, float64(c[0]))
		hi := mathMin(x1, float64(c[1]))
		if ov := hi - lo; ov > bestOv {
			best, bestOv = i, ov
		}
	}
	if bestOv < float64(d.cardWidth())*0.4 {
		return -1 // 框跨太多列，不可信
	}
	return best
}

func (d *dispatch) cardWidth() int {
	if len(d.p.Cards) == 0 || len(d.p.Cards[0]) != 2 {
		return 120
	}
	return d.p.Cards[0][1] - d.p.Cards[0][0]
}

// cardsSpacing 相邻两列的 ref 间距（默认 120）。用基准值算，不受对齐平移影响。
func (d *dispatch) cardsSpacing() int {
	if len(d.cards0) >= 2 && len(d.cards0[0]) == 2 && len(d.cards0[1]) == 2 {
		if v := d.cards0[1][0] - d.cards0[0][0]; v > 0 {
			return v
		}
	}
	return 120
}

// templatesFor 取某个式神名的模板路径（缩放到 TemplateW）。
//
// 必须加载**全部皮肤**：index.json 里按 01_默认、02_觉醒… 排列，
// 只取第一张会漏掉游戏里显示觉醒皮肤的卡（2026-12-04 座敷童子觉醒是第一张推荐却点不动）。
func (d *dispatch) templatesFor(name string) []string {
	if t, ok := d.tpls[name]; ok {
		return t
	}
	var source []string
	if explicit := d.p.AdvisorImages[name]; explicit != "" {
		source = []string{explicit}
	} else if d.p.BustIndex != "" {
		source = lookupBustIndexes(d.p.BustIndex, name)
	}
	if len(source) == 0 {
		d.tpls[name] = nil
		return nil
	}
	scaled := make([]string, 0, len(source))
	for _, path := range source {
		s, err := prepareTemplate(path, d.p.TemplateW)
		if err != nil {
			// 必须跳过而不是把原路径塞回去：Maa 的 FeatureMatch 拿到一个读不了的模板
			// （早期图库里有 814 张扩展名是 .png 实际是 WebP 的文件）会让**整次**识别返回 0 点，
			// 一个坏文件就能把好模板一起废掉。跳过它，剩下的照样能匹配。
			logf("%s: 模板不可用，跳过 %s: %v", delegationDispatchName, path, err)
			continue
		}
		scaled = append(scaled, s)
	}
	if len(scaled) == 0 {
		d.tpls[name] = nil
		return nil
	}
	d.tpls[name] = scaled
	return scaled
}

var bustIndexCache map[string][]string

// lookupBustIndexes 从 data/wiki_busts/index.json 取该式神的**全部**半身像。
func lookupBustIndexes(indexPath, name string) []string {
	if bustIndexCache == nil {
		bustIndexCache = map[string][]string{}
		raw, err := os.ReadFile(indexPath)
		if err == nil {
			var entries []struct {
				Name string `json:"name"`
				Path string `json:"path"`
			}
			if jsonErr := json.Unmarshal(raw, &entries); jsonErr == nil {
				// index.json 的 path 是相对 busts/ 的（比 index.json 深一层）
				base := indexPath
				for i := len(base) - 1; i >= 0; i-- {
					if base[i] == '/' || base[i] == '\\' {
						base = base[:i]
						break
					}
				}
				base = base + "/busts"
				for _, e := range entries {
					if e.Name == "" || e.Path == "" {
						continue
					}
					full := base + "/" + strings.ReplaceAll(e.Path, "/", string(os.PathSeparator))
					bustIndexCache[e.Name] = append(bustIndexCache[e.Name], full)
				}
			} else {
				logf("%s: 半身像索引解析失败: %v", delegationDispatchName, jsonErr)
			}
		} else {
			logf("%s: 半身像索引读取失败: %v", delegationDispatchName, err)
		}
	}
	return bustIndexCache[name]
}

// knownBustNames 返回半身像库里所有式神名（用作 OCR 连写名字的分词词典）。
//
// 为什么需要：推荐式神那一行的三个名字经常**连成一条**没有间隔（实测
// 「招福达摩奉为达摩大吉达摩」13 个字一条），按单条名字处理会被 6 字上限直接丢掉，
// 于是三个推荐全部认不出来。有了这份词典就能像 recommend.go 那样把它切开。
func knownBustNames(indexPath string) map[string]struct{} {
	if indexPath == "" {
		return map[string]struct{}{}
	}
	lookupBustIndexes(indexPath, "") // 触发一次加载
	set := make(map[string]struct{}, len(bustIndexCache))
	for name := range bustIndexCache {
		set[name] = struct{}{}
	}
	return set
}

// ───────────────────────── 坐标 ─────────────────────────

// px / py 把 ref 坐标换算成截图坐标（Maa 的 ROI 与点击都用截图坐标）。
func (d *dispatch) px(x float64) int { return d.ox + int(x*d.sx) }
func (d *dispatch) py(y float64) int { return d.oy + int(y*d.sy) }

func (d *dispatch) refRect(v []int) maa.Rect {
	return maa.Rect{
		d.px(float64(v[0])), d.py(float64(v[1])),
		int(float64(v[2]) * d.sx), int(float64(v[3]) * d.sy),
	}
}

// contentScale 求「游戏画面」在截图里的位置与缩放。
//
// Maa 的 screencap 会把客户区缩到 0.9 再贴到 1278×720 画布左上角、右下留黑边
// （2026-12-01 实测：客户区 1136×640 → 内容区 1023×576 @(0,0)）。不去掉这层
// 黑边，所有 ROI 都会整体偏大 11%，识别必然全空。
func contentScale(img *image.RGBA, refW, refH int) (ox, oy int, sx, sy float64) {
	b := img.Bounds()
	maxX, maxY := b.Dx(), b.Dy()
	nonBlack := func(x, y int) bool {
		r, g, bl, _ := img.At(x, y).RGBA()
		return r>>8+g>>8+bl>>8 > 12
	}
	// 从右往左找第一列有内容的
	for x := b.Dx() - 1; x >= 0; x-- {
		hit := false
		for y := 0; y < b.Dy(); y += 2 {
			if nonBlack(x, y) {
				hit = true
				break
			}
		}
		if hit {
			maxX = x + 1
			break
		}
	}
	for y := b.Dy() - 1; y >= 0; y-- {
		hit := false
		for x := 0; x < b.Dx(); x += 2 {
			if nonBlack(x, y) {
				hit = true
				break
			}
		}
		if hit {
			maxY = y + 1
			break
		}
	}
	// 内容区宽高比要贴合 ref，否则说明没找到黑边（整屏都是有效内容）
	if maxX <= 0 || maxY <= 0 {
		return 0, 0, float64(b.Dx()) / float64(refW), float64(b.Dy()) / float64(refH)
	}
	ratio := float64(maxX) / float64(maxY)
	want := float64(refW) / float64(refH)
	if ratio < want*0.9 || ratio > want*1.1 {
		return 0, 0, float64(b.Dx()) / float64(refW), float64(b.Dy()) / float64(refH)
	}
	return 0, 0, float64(maxX) / float64(refW), float64(maxY) / float64(refH)
}

func (d *dispatch) stripRect(img *image.RGBA) (image.Rectangle, bool) {
	v := d.p.StripROI
	r := image.Rect(
		d.px(float64(v[0])), d.py(float64(v[1])),
		d.px(float64(v[0]+v[2])), d.py(float64(v[1]+v[3])),
	).Intersect(img.Bounds())
	if r.Empty() {
		return r, false
	}
	return r, true
}

// cardCenter 第 col 列卡片中心的**截图坐标**。
//
// y 取卡片条竖向中点，**不能**取「战」字徽标那一行（y≈522）：那一带是名字/体力，
// 点上去游戏不认（实测点了 5 次一张都没选上）。
// 返回值是识别用的截图坐标；tap 内部会换算成客户区坐标（两者在 DPI 缩放下不等）。
func (d *dispatch) cardCenter(col int) (int, int) {
	cx, cy := d.cardCenterRef(col)
	return d.px(float64(cx)), d.py(float64(cy))
}

// cardCenterRef 同一张卡的 ref 坐标（自己发 PostMessage 拖拽时用）。
func (d *dispatch) cardCenterRef(col int) (int, int) {
	c := d.p.Cards[col]
	cx := float64(c[0]+c[1]) / 2
	cy := float64(d.p.StripROI[1]) + float64(d.p.StripROI[3])*0.45
	return int(cx), int(cy)
}

// slotCenter 第 slot 个出战位中心（ref 坐标）。
func (d *dispatch) slotCenter(slot int) (int, int) {
	s := d.p.Slots[slot]
	return s[0], s[1]
}

// dragRef 用 PostMessage 做一次真实拖动：ref 坐标 → 客户区坐标。
// slow=true 用翻卡片条参数（慢，防跳卡）；false 用放置参数（快，短距离必须快）。
func (d *dispatch) dragRef(x1, y1, x2, y2 int, slow bool) bool {
	if d.hwnd == 0 || d.cw <= 0 || d.ch <= 0 {
		return false
	}
	rx := float64(d.cw) / float64(d.refW)
	ry := float64(d.ch) / float64(d.refH)
	cx1, cy1 := int(float64(x1)*rx), int(float64(y1)*ry)
	cx2, cy2 := int(float64(x2)*rx), int(float64(y2)*ry)
	if slow {
		return dragClient(d.hwnd, cx1, cy1, cx2, cy2, d.p.DragSteps, d.p.DragStepMS)
	}
	// 放置路径（2026-12-08 按用户真机观察整改）：起点 → **垂直向上拖出卡片条** →
	// 在空白带里水平移到目标列 → **垂直落下**。
	//
	// 为什么先上再左右：
	//   · 第 1、2 位的水平位移只有 36~190px，太短的斜线会被游戏当成「按住/点击」，
	//     结果卡没被拿起来，落点自然不稳（第 1、2 位反复失败的主因）。
	//   · 先来一段 ~200px 的竖直位移，手势明确是拖拽；上移到出战位上方 70px 的空白带，
	//     水平段就不经过任何出战位，不会被中途「悬停即放置」带偏。
	// 拐点各停 70ms：游戏要一点时间确认落点，冲过去实测会偏 10px 以上。
	liftY := cy2 - int(70*ry)
	if minY := int(24 * ry); liftY < minY {
		liftY = minY
	}
	if liftY > cy1 {
		liftY = cy1 // 起点本来就更高，别往下走
	}
	return dragClientPathPause(d.hwnd,
		[][2]int{{cx1, cy1}, {cx1, liftY}, {cx2, liftY}, {cx2, cy2}},
		d.p.PlaceSteps, d.p.PlaceStepMS, 70)
	// 旧路径（先斜到目标正上方再垂直落）保留说明，便于回退：
	// 起点 → 目标正上方 → 垂直落下，斜线段在卡片条里滑过，短距离时被判成点击。
}

// ───────────────────────── 小工具 ─────────────────────────

func countTrue(v []bool) int {
	n := 0
	for _, b := range v {
		if b {
			n++
		}
	}
	return n
}

func firstFalse(v []bool) int {
	for i, b := range v {
		if !b {
			return i
		}
	}
	return -1
}

func mathMax(a, b float64) float64 {
	if a > b {
		return a
	}
	return b
}

func mathMin(a, b float64) float64 {
	if a < b {
		return a
	}
	return b
}

// iround 四舍五入到整数（负数对称），用于把截图像素偏移换回 ref 像素。
func iround(v float64) int {
	if v < 0 {
		return -int(-v + 0.5)
	}
	return int(v + 0.5)
}
