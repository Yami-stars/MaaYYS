// 式神委派「列表下滑」：当委派列表被系列委派（鸟之护 / 虫之印）挤下去时，
// 把列表向下滑一屏，让原本的四个委派重新露出来。
//
// 为什么需要独立动作：列表是**竖向可拖动**的容器，一屏只放得下 4 个委派；
// 出现「鸟之护」「虫之印」这两个系列任务时，它们排在前面，把「弥助的画」
// 「伊吹的藤球」「会说话的佛像」「茶香满屋」等整体往下压，后面的委派就落到
// 可视区之外。13 个「委派-xxx」节点是各自 OCR 名字再点，看不见自然点不到，
// 于是就出现「明明有这个委派却找不到」。
package main

import (
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const delegationScrollName = "DelegationListScroll"

type listScrollParams struct {
	Ref    []int `json:"ref"`
	ListROI []int `json:"list_roi"`
	// DragFrom / DragTo 列表拖动的起止点（ref 坐标），默认从下往上拖 = 内容向下滚。
	DragFrom []int `json:"drag_from"`
	DragTo   []int `json:"drag_to"`
	// MaxScrolls 一次委派流程里最多滑几次，防止在底部无限循环。
	MaxScrolls int `json:"max_scrolls"`
	Steps      int `json:"steps"`
	StepMS     int `json:"step_ms"`
	SettleMS   int `json:"settle_ms"`
	Hwnd       uintptr `json:"hwnd"`
}

// scrollState 记录「本轮已经滑了几次」。
// 只有滑动失败（列表到底/拖不动）才需要它，用时间窗做自动复位：
// 同一次委派流程里的滑动都发生在开头几秒内，隔开 30s 就是新的一轮。
var scrollState struct {
	count    int
	lastTime time.Time
}

func actDelegationListScroll(ctx *maa.Context, arg *maa.CustomActionArg) (ok bool) {
	p, err := unmarshalParam[listScrollParams](arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", delegationScrollName, err)
		return false
	}
	if len(p.Ref) != 2 || p.Ref[0] <= 0 {
		p.Ref = []int{1136, 640}
	}
	if len(p.ListROI) != 4 {
		// 比「委派-xxx」节点的 ROI 略宽一点：既覆盖名字列，也覆盖左侧小图标区
		p.ListROI = []int{950, 100, 180, 520}
	}
	if len(p.DragFrom) != 2 {
		p.DragFrom = []int{1020, 520}
	}
	if len(p.DragTo) != 2 {
		p.DragTo = []int{1020, 260}
	}
	if p.MaxScrolls <= 0 {
		p.MaxScrolls = 3
	}
	if p.Steps <= 0 {
		p.Steps = 24
	}
	if p.StepMS <= 0 {
		p.StepMS = 12
	}
	if p.SettleMS <= 0 {
		p.SettleMS = 800
	}

	if time.Since(scrollState.lastTime) > 30*time.Second {
		scrollState.count = 0
	}
	if scrollState.count >= p.MaxScrolls {
		logf("%s: 本轮已经滑了 %d 次，不再滑（列表应该到底了）", delegationScrollName, scrollState.count)
		return false
	}

	hwnd := p.Hwnd
	if hwnd == 0 {
		hwnd = findGameWindow("阴阳师")
	}
	if !ensureWindow(hwnd) {
		logf("%s: 游戏窗口不可用，请先把窗口还原", delegationScrollName)
		return false
	}
	cw, ch := clientSize(hwnd)

	// 先确认真的在「式神委派」列表页再拖。
	//
	// 为什么必须挡：这个动作挂在「式神委派16」的 on_error 上，而 on_error 在
	// 「列表里没有启用中的委派」时也会触发——那时可能已经不在列表页（实测 2026-12-08
	// 出发之后跑到「式神录」，照样拖了一下，把式神录的格子滑动）。用左上角标题 OCR 挡掉。
	if !onDelegationList(ctx, hwnd, p.Ref) {
		logf("%s: 当前不在委派列表页（左上标题没有「委派」），不滑动", delegationScrollName)
		return false
	}

	before, okBefore := dlistNames(ctx, p, hwnd)
	if !okBefore {
		logf("%s: 滑动前读列表失败，按「该滑」处理", delegationScrollName)
	}

	scrollState.count++
	// 必须同时刷新时间戳：否则 time.Since(lastTime) 永远是几十小时，
	// 每次进来都把 count 清零，max_scrolls 形同虚设（会一直往下拖）。
	scrollState.lastTime = time.Now()
	logf("%s: 第 %d 次下滑列表（%v → %v），当前可见：%s",
		delegationScrollName, scrollState.count, p.DragFrom, p.DragTo, strings.Join(before, "、"))
	if !dragRefCoord(hwnd, cw, ch, p.Ref, p.DragFrom, p.DragTo, p.Steps, p.StepMS) {
		logf("%s: 列表拖动失败", delegationScrollName)
		return false
	}
	time.Sleep(time.Duration(p.SettleMS) * time.Millisecond)

	after, okAfter := dlistNames(ctx, p, hwnd)
	if !okAfter {
		return true // 读不到就按滑到了处理，让流程再试一次识别
	}
	if sameNameSet(before, after) {
		logf("%s: 滑完列表没变（可见：%s），判定到底", delegationScrollName, strings.Join(after, "、"))
		return false
	}
	logf("%s: 滑完可见：%s", delegationScrollName, strings.Join(after, "、"))
	return true
}

// dlistNames 读当前列表里的委派名（纵向排序）。
func dlistNames(ctx *maa.Context, p listScrollParams, hwnd uintptr) ([]string, bool) {
	img, err := grabScreen(ctx)
	if err != nil {
		return nil, false
	}
	ox, oy, sx, sy := contentScale(img, p.Ref[0], p.Ref[1])
	roi := maa.Rect{
		ox + int(float64(p.ListROI[0])*sx), oy + int(float64(p.ListROI[1])*sy),
		int(float64(p.ListROI[2]) * sx), int(float64(p.ListROI[3]) * sy),
	}
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{ROI: maa.NewTargetRect(roi), Threshold: 0.3, OrderBy: maa.OCROrderByVertical},
		img,
	)
	if err != nil || detail == nil || detail.Results == nil {
		return nil, false
	}
	names := make([]string, 0, 8)
	for _, res := range detail.Results.All {
		ocr, okOCR := res.AsOCR()
		if !okOCR || ocr == nil {
			continue
		}
		t := strings.TrimSpace(ocr.Text)
		if !looksLikeTaskName(t) {
			continue
		}
		names = append(names, t)
	}
	return names, true
}

// sameNameSet 判断两页的名字集合是否一样（顺序无关，避免 OCR 排序抖动误判）。
func sameNameSet(a, b []string) bool {
	if len(a) != len(b) {
		return false
	}
	seen := make(map[string]int, len(a))
	for _, s := range a {
		seen[s]++
	}
	for _, s := range b {
		if seen[s] == 0 {
			return false
		}
		seen[s]--
	}
	return true
}

// onDelegationList 用左上角标题判断当前是不是「式神委派」列表页。
func onDelegationList(ctx *maa.Context, hwnd uintptr, ref []int) bool {
	img, err := grabScreen(ctx)
	if err != nil {
		return false
	}
	ox, oy, sx, sy := contentScale(img, ref[0], ref[1])
	roi := maa.Rect{
		ox + int(28*sx), oy + int(7*sy),
		int(float64(262) * sx), int(float64(106) * sy),
	}
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{ROI: maa.NewTargetRect(roi), Threshold: 0.3},
		img,
	)
	if err != nil || detail == nil || detail.Results == nil {
		return false
	}
	for _, res := range detail.Results.All {
		ocr, okOCR := res.AsOCR()
		if !okOCR || ocr == nil {
			continue
		}
		if strings.Contains(strings.ReplaceAll(ocr.Text, " ", ""), "委派") {
			return true
		}
	}
	return false
}
