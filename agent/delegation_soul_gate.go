package main

import (
	"image"
	"strings"
	"time"

	"github.com/MaaXYZ/maa-framework-go/v4"
)

// DelegationRequireSoulGate 是「虫之印必须有巫蛊师」的独立前置动作。
//
// 为什么不塞进 DelegationDispatch：
// `式神委派-识别推荐式神.next` 有三个 DirectHit 兄弟节点（虫之印 / 未满也出发 / 普通），
// Maa 对 DirectHit 兄弟不按 next 顺序挑，实测 5/5 次都是普通版抢先命中，
// 挂在虫之印调度节点上的检查代码一次都没跑到（2026-12-08 五次真机）。
// 现在改成挂在 `式神委派10`（所有委派共用，点「委派式神」进选人页）之后，
// 用顶部提示文字自行判断是不是虫之印：
//   - 不是 → 直接放行（返回 true），其他委派完全不受影响；
//   - 是   → 点「全部」→ 点「R」筛 R 品阶 → 逐屏数巫蛊师 → 恢复「全部」：
//     · 有 → 把巫蛊师模板缓存进全局 gateState，放行给后续选人节点；
//     · 无 → 打日志「阴阳师大人未拥有巫蛊师，已跳过该委托」，返回 false，
//           走 on_error → 式神委派15 → 式神委派6 回列表继续下一个委派。
//
// 选人节点读 gateState 拿到巫蛊师模板，优先点满巫蛊师再补推荐式神。
const delegationGateName = "DelegationRequireSoulGate"

type soulGateParams struct {
	Ref       []int  `json:"ref"`
	HintROI   []int  `json:"hint_roi"`   // 顶部「该任务必须要有巫蛊师…」提示区（ref）
	HintText  string `json:"hint_text"` // 命中关键词，默认「巫蛊师」
	// BackBtn 选人页左上角的返回箭头（ref 坐标），没巫蛊师时点它回委派列表。
	// 不能用 `式神委派15`：那是详情页右侧的「返回」按钮（roi 903,237），选人页识别不到，
	// 2026-12-08 实测导致 Maa 一直在门槛节点上重试、游戏卡在选人页。
	BackBtn     []int  `json:"back_btn"`
	RequireSoul string `json:"require_soul"`
	// 下面与 dispatchParams 同名字段直接复用其 JSON 键。
	FilterAll []int `json:"filter_all"`
	FilterR   []int `json:"filter_r"`
	ResetGapMS int  `json:"reset_gap_ms"`
	BustIndex string `json:"bust_index"`
	TemplateW int `json:"template_width"`
	MaxPages  int `json:"max_pages"`
	Cards     [][]int `json:"cards"`
	StripROI  []int `json:"strip_roi"`
	Slots     [][]int `json:"slots"`
	BadgeDX   int `json:"badge_dx"`
	BadgeY    []int `json:"badge_y"`
	AdvisorROI []int `json:"advisor_roi"`
	AdvisorMinPoints int `json:"advisor_min_points"`
	MinPoints int `json:"min_points"`
	Up        int `json:"up"`
	Ratio     float64 `json:"ratio"`
	MatchMode string `json:"match_mode"`
	DragSteps int `json:"drag_steps"`
	DragStepMS int `json:"drag_step_ms"`
	Hwnd      uintptr `json:"hwnd"`
	DryRun    bool `json:"dry_run"`
	DebugDir  string `json:"debug_dir"`
}

// gateState 把前置节点找到的巫蛊师模板跨节点传给选人调度节点。
// 同一 agent 进程内多个自定义动作共享包级变量；每次进前置节点都先清空。
var gateState struct {
	active bool
	name   string
	tpls   []string
	count  int
}

func actDelegationRequireSoulGate(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	p, err := unmarshalParam[soulGateParams](arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", delegationGateName, err)
		return false
	}
	gateState.active = false
	gateState.tpls = nil
	gateState.count = 0

	if p.RequireSoul == "" {
		p.RequireSoul = "巫蛊师"
	}
	hint := p.HintText
	if hint == "" {
		hint = "巫蛊师"
	}
	if len(p.HintROI) != 4 {
		p.HintROI = []int{400, 45, 360, 85}
	}

	d := &dispatch{p: soulGateToDispatchParams(p)}
	d.applyDefaults()

	img, err := grabScreen(ctx)
	if err != nil {
		logf("%s: 截图失败: %v", delegationGateName, err)
		return false
	}
	d.ox, d.oy, d.sx, d.sy = contentScale(img, d.refW, d.refH)
	d.hwnd = p.Hwnd
	if d.hwnd == 0 {
		d.hwnd = findGameWindow("阴阳师")
	}
	if d.hwnd != 0 && !ensureWindow(d.hwnd) {
		logf("%s: 游戏窗口不可用，直接放行", delegationGateName)
		return true
	}
	if d.hwnd != 0 {
		d.cw, d.ch = clientSize(d.hwnd)
	}

	// ── 1) 顶部提示判定：不是虫之印类任务就直接放行 ──
	if !gateHasHint(ctx, d, img, p.HintROI, hint) {
		logf("%s: 顶部无「%s」提示，不是门槛委托，放行", delegationGateName, hint)
		return true
	}
	logf("%s: 顶部命中「%s」，开始检查 %s", delegationGateName, hint, p.RequireSoul)

	// ── 2) 点全部 → 点 R → 逐屏 FeatureMatch 数巫蛊师 → 恢复全部 ──
	n, ok := d.countRequireSoul(ctx, img, p.RequireSoul)
	if !ok || n == 0 {
		logf("阴阳师大人未拥有%s，已跳过该委托", p.RequireSoul)
		// 自己在选人页点左上角返回箭头回列表：on_error 里没有能用的返回节点
		// （式神委派15 是详情页的「返回」，选人页识别不到，实测会死循环）。
		back := p.BackBtn
		if len(back) != 2 {
			back = []int{44, 38}
		}
		d.tapRef(ctx, back)
		time.Sleep(1800 * time.Millisecond)
		return false
	}
	logf("%s: 已确认拥有 %s ×%d（R 品阶筛选后逐屏统计）", delegationGateName, p.RequireSoul, n)

	// ── 3) 缓存模板给后续选人节点，优先点满巫蛊师 ──
	gateState.active = true
	gateState.name = p.RequireSoul
	gateState.tpls = append([]string(nil), d.requiredSoulTpls...)
	gateState.count = n
	return true
}

// gateHasHint 在顶部提示区 OCR，判断有没有指定关键词。
func gateHasHint(ctx *maa.Context, d *dispatch, img *image.RGBA, roi []int, hint string) bool {
	r := maa.Rect{
		d.ox + int(float64(roi[0])*d.sx),
		d.oy + int(float64(roi[1])*d.sy),
		int(float64(roi[2])*d.sx),
		int(float64(roi[3])*d.sy),
	}
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{ROI: maa.NewTargetRect(r), Threshold: 0.3},
		img,
	)
	if err != nil || detail == nil || detail.Results == nil {
		return false
	}
	for _, res := range detail.Results.All {
		ocr, ok := res.AsOCR()
		if !ok || ocr == nil {
			continue
		}
		if strings.Contains(strings.ReplaceAll(ocr.Text, " ", ""), hint) {
			return true
		}
	}
	return false
}

// soulGateToDispatchParams 把前置节点的参数转成 dispatchParams，
// 让 countRequireSoul 能复用现有的筛选/翻页/对齐/匹配实现。
func soulGateToDispatchParams(p soulGateParams) dispatchParams {
	return dispatchParams{
		Ref: p.Ref, Slots: p.Slots, StripROI: p.StripROI, Cards: p.Cards,
		BadgeDX: p.BadgeDX, BadgeY: p.BadgeY, AdvisorROI: p.AdvisorROI,
		MaxPages: p.MaxPages, BustIndex: p.BustIndex, TemplateW: p.TemplateW,
		MinPoints: p.MinPoints, Up: p.Up, Ratio: p.Ratio,
		MatchMode: p.MatchMode, AdvisorMinPoints: p.AdvisorMinPoints,
		FilterAll: p.FilterAll, FilterR: p.FilterR, ResetGapMS: p.ResetGapMS,
		DragSteps: p.DragSteps, DragStepMS: p.DragStepMS,
		Hwnd: p.Hwnd, DryRun: p.DryRun, DebugDir: p.DebugDir,
		RequireSoul: p.RequireSoul,
	}
}
