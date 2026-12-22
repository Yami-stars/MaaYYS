package main

import (
	"encoding/json"
	"fmt"
	"image"
	"math"
	"sort"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

// ───────────────────── 式神委派：推荐式神边框闪烁检测 ─────────────────────
//
// 原理（2026-11-24 录屏实测，见 docs/式神识别-图库方案.md §10）：
// 委派详情页里，游戏用「周期性呼吸发光的边框」标记推荐式神。
// 实测（静止段 271 帧）：闪烁卡边框亮度 90↔240、周期约 1.5s，而卡面动画只在局部像素，
// 用「帧对 diff 的 y 方向中位数」可干净区分：闪烁边框 28~33，卡面动画 5~8。
//
// 「战」字不是推荐标记（只是已派出状态），OCR 名字又受限于 Unity 输入框不接受粘贴，
// 所以闪烁是唯一可靠的推荐信号。

const (
	flickerDefaultFrames    = 9   // 连拍帧数
	flickerDefaultInterval  = 180 * time.Millisecond // 帧间隔（周期 1.5s，采样 ~0.18s）
	flickerDefaultGap       = 2   // 帧对间隔（跳 2 帧 ≈ 0.36s，避开相邻帧的编码噪声）
	flickerDefaultThreshold = 22.0 // 同步波动阈值（实测闪烁 28~33 / 动画 5~8）
	flickerMinEdgeLen       = 30  // 边框竖线最小高度
)

type flickerParams struct {
	// roi 是候选卡区（MAA 坐标）。留空则用默认。
	Roi []int `json:"roi"`
	// cards 是每张卡的 x 边界（相对 roi.left）。留空则自动检测卡片分隔。
	// 每项 [left_edge_x, right_edge_x]。
	Cards [][]int `json:"cards"`
	// 采样边框的 y 范围（相对 roi.top）。留空则取 roi 中部 70%。
	YTop    int `json:"y_top"`
	YBottom int `json:"y_bottom"`
	// 阈值与采样参数（可调）
	Threshold int `json:"threshold"`
	Frames    int `json:"frames"`
	IntervalMs int `json:"interval_ms"`
	// click=true 时自动点击找到的闪烁卡；false 只记录不点。
	Click bool `json:"click"`
	// max_click 单次最多点几张（防止误点多张）
	MaxClick int `json:"max_click"`
}

// flickerEdge 是一张卡的一条待检竖边。
type flickerEdge struct {
	card int
	x    int // 绝对 x（图像坐标）
}

// flickerSample 记录一条边在每帧的亮度中位数。
type flickerSample struct {
	edge   flickerEdge
	values []float64
}

// actDelegationFlicker 连拍 N 帧，找出边框在闪烁的推荐式神卡，可选自动点击。 [待真机校准：坐标]
func actDelegationFlicker(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	p, err := unmarshalParam[flickerParams](arg.CustomActionParam)
	if err != nil {
		return paramErr("DelegationFlicker", err)
	}
	if p.Threshold == 0 {
		p.Threshold = int(flickerDefaultThreshold)
	}
	if p.Frames == 0 {
		p.Frames = flickerDefaultFrames
	}
	if p.IntervalMs == 0 {
		p.IntervalMs = int(flickerDefaultInterval.Milliseconds())
	}
	if p.MaxClick == 0 {
		p.MaxClick = 8
	}

	ctrl := controllerOf(ctx)
	if ctrl == nil {
		logf("DelegationFlicker: no controller")
		return false
	}

	// 连拍：PostScreencap + Wait。首帧用于确定 ROI / 卡片边界。
	frames := make([]image.Image, 0, p.Frames)
	for i := 0; i < p.Frames; i++ {
		job, err := ctrl.PostScreencap()
		if err != nil {
			logf("DelegationFlicker: screencap %d failed: %v", i, err)
			return false
		}
		if !job.Wait().Success() {
			logf("DelegationFlicker: screencap %d job failed", i)
			return false
		}
		img, err := ctrl.CacheImage()
		if err != nil || img == nil {
			logf("DelegationFlicker: cache image %d failed: %v", i, err)
			return false
		}
		// CacheImage 返回的是内部缓存，必须复制一份，否则下一帧会覆盖
		cp := image.NewRGBA(image.Rect(0, 0, img.Bounds().Dx(), img.Bounds().Dy()))
		for y := 0; y < img.Bounds().Dy(); y++ {
			for x := 0; x < img.Bounds().Dx(); x++ {
				cp.Set(x, y, img.At(img.Bounds().Min.X+x, img.Bounds().Min.Y+y))
			}
		}
		frames = append(frames, cp)
		if i < p.Frames-1 {
			time.Sleep(time.Duration(p.IntervalMs) * time.Millisecond)
		}
	}
	w, h := frames[0].Bounds().Dx(), frames[0].Bounds().Dy()
	logf("DelegationFlicker: captured %d frames %dx%d", len(frames), w, h)

	// 确定 ROI
	rx, ry, rw, rh := 0, int(float64(h)*0.78), w, int(float64(h)*0.22)
	if len(p.Roi) == 4 {
		rx, ry, rw, rh = p.Roi[0], p.Roi[1], p.Roi[2], p.Roi[3]
	}
	if rx < 0 { rx = 0 }
	if ry < 0 { ry = 0 }
	if rx+rw > w { rw = w-rx }
	if ry+rh > h { rh = h-ry }
	if rw <= 0 || rh <= 0 {
		logf("DelegationFlicker: invalid roi %d,%d,%d,%d", rx, ry, rw, rh)
		return false
	}

	// 确定每张卡的左右边界
	cards := p.Cards
	if len(cards) == 0 {
		cards = detectCardColumns(frames[0], rx, ry, rw, rh)
	}
	logf("DelegationFlicker: roi=%d,%d,%d,%d cards=%d", rx, ry, rw, rh, len(cards))

	// 采样 y 范围
	y0, y1 := ry+int(float64(rh)*0.15), ry+int(float64(rh)*0.9)
	if p.YTop >= 0 && p.YBottom > p.YTop {
		y0, y1 = ry+p.YTop, ry+p.YBottom
	}
	if y1-y0 < flickerMinEdgeLen {
		y0, y1 = ry, ry+rh
	}

	// 采样每条边的亮度中位数序列
	var edges []flickerEdge
	for ci, c := range cards {
		if len(c) != 2 { continue }
		for _, ex := range c {
			ax := rx + ex
			if ax >= 0 && ax < w {
				edges = append(edges, flickerEdge{card: ci, x: ax})
			}
		}
	}
	samples := make([]flickerSample, len(edges))
	for i, e := range edges {
		samples[i] = flickerSample{edge: e, values: make([]float64, len(frames))}
		for fi, img := range frames {
			samples[i].values[fi] = columnMedianLuma(img, e.x, y0, y1)
		}
	}

	// 判定：帧对 diff（跳 gap 帧）的中位数取 max
	flickering := map[int]float64{}
	for _, s := range samples {
		peak := 0.0
		for i := 0; i+flickerDefaultGap < len(s.values); i++ {
			d := math.Abs(s.values[i+flickerDefaultGap] - s.values[i])
			if d > peak { peak = d }
		}
		if peak >= float64(p.Threshold) {
			if prev, ok := flickering[s.edge.card]; !ok || peak > prev {
				flickering[s.edge.card] = peak
			}
		}
		logf("DelegationFlicker: card%d edge x=%d peak=%.1f %s",
			s.edge.card+1, s.edge.x, peak, map[bool]string{true:"FLICKER", false:"static"}[peak>=float64(p.Threshold)])
	}

	if len(flickering) == 0 {
		// 没有检测闪烁卡时不要失败：直接点「一键选择」兜底，保持流程继续，
		// 避免每次都产生 FAIL 日志 / on_error 截图 / on_error 回落。
		logf("DelegationFlicker: no flickering card found, falling back to 一键选择")
		if p.Click && tapFallbackOneClick(ctx) {
			return true
		}
		return false
	}

	// 按波动从大到小排序
	ids := make([]int, 0, len(flickering))
	for id := range flickering { ids = append(ids, id) }
	sort.Slice(ids, func(i, j int) bool { return flickering[ids[i]] > flickering[ids[j]] })
	logf("DelegationFlicker: found %d flickering cards: %v", len(ids), ids)

	// 点击闪烁卡中心（可选）
	if p.Click {
		clicked := 0
		for _, id := range ids {
			if clicked >= p.MaxClick { break }
			if id < 0 || id >= len(cards) { continue }
			c := cards[id]
			cx := rx + (c[0]+c[1])/2
			cy := (y0+y1)/2
			if tap(ctx, int32(cx), int32(cy)) {
				logf("DelegationFlicker: clicked card%d at (%d,%d)", id+1, cx, cy)
				clicked++
			}
			time.Sleep(250 * time.Millisecond)
		}
	}

	detail, _ := json.Marshal(map[string]any{
		"flickering": ids,
		"peaks": flickering,
	})
	logf("DelegationFlicker: detail=%s", detail)
	return true
}

// tapFallbackOneClick 点选人页右上角的「一键选择」按钮（1280×720 坐标）。
// 检测不到闪烁卡时用来自检兜底，避免整条委派链因 Custom action 返回 false 而中断。
func tapFallbackOneClick(ctx *maa.Context) bool {
	const x, y = 1160, 469
	if tap(ctx, int32(x), int32(y)) {
		logf("DelegationFlicker: fallback tapped 一键选择 @(%d,%d)", x, y)
		return true
	}
	logf("DelegationFlicker: fallback tap failed")
	return false
}

// columnMedianLuma 取图像 x 列在 [y0,y1) 的亮度中位数。
// 用中位数而非均值：整条竖边同步闪烁时中位数高；卡面局部动画中位数低。
func columnMedianLuma(img image.Image, x, y0, y1 int) float64 {
	b := img.Bounds()
	if x < b.Min.X || x >= b.Max.X { return 0 }
	if y0 < b.Min.Y { y0 = b.Min.Y }
	if y1 > b.Max.Y { y1 = b.Max.Y }
	if y1 <= y0 { return 0 }
	vals := make([]float64, 0, y1-y0)
	for y := y0; y < y1; y++ {
		r, g, bl, _ := img.At(x, y).RGBA()
		// RGBA() 返回 16 位，右移 8 得 8 位
		vals = append(vals, float64((r>>8)*299+(g>>8)*587+(bl>>8)*114)/1000.0)
	}
	sort.Float64s(vals)
	n := len(vals)
	if n == 0 { return 0 }
	if n%2 == 1 { return vals[n/2] }
	return (vals[n/2-1] + vals[n/2]) / 2
}

// detectCardColumns 从首帧自动检测候选卡的左右边框 x（相对 roi.left）。
// 方法：对 roi 内每列算「竖直方向边缘强度」，找间隔均匀的强边缘对。
// 检测失败时返回空，由参数 cards 兜底。
func detectCardColumns(img image.Image, rx, ry, rw, rh int) [][]int {
	b := img.Bounds()
	y0, y1 := ry+rh/4, ry+rh*3/4
	if y0 < b.Min.Y { y0 = b.Min.Y }
	if y1 > b.Max.Y { y1 = b.Max.Y }
	colEdge := make([]float64, rw)
	for i := 0; i < rw; i++ {
		x := rx + i
		if x < b.Min.X || x+1 >= b.Max.X { continue }
		sum := 0.0
		for y := y0; y < y1; y += 2 {
			l1 := luma8(img, x, y)
			l2 := luma8(img, x+1, y)
			sum += math.Abs(l1 - l2)
		}
		colEdge[i] = sum / float64((y1-y0)/2)
	}
	// 找局部峰值且强度足够的列。阈值取 8（真机边框对比度约 20~60，
	// 设高了会在低对比度皮肤卡上漏检）。
	type peak struct{ x int; v float64 }
	var peaks []peak
	for i := 2; i < rw-2; i++ {
		if colEdge[i] > 8 && colEdge[i] >= colEdge[i-1] && colEdge[i] >= colEdge[i+1] {
			peaks = append(peaks, peak{i, colEdge[i]})
		}
	}
	// 合并相邻峰（<-6px）
	merged := make([]peak, 0, len(peaks))
	for _, p := range peaks {
		if len(merged) > 0 && p.x-merged[len(merged)-1].x <= 6 {
			if p.v > merged[len(merged)-1].v { merged[len(merged)-1] = p }
			continue
		}
		merged = append(merged, p)
	}
	// 两两配对成卡片左右边（要求间距 60~200）
	var cards [][]int
	for i := 0; i+1 < len(merged); i++ {
		gap := merged[i+1].x - merged[i].x
		if gap >= 60 && gap <= 200 {
			cards = append(cards, []int{merged[i].x, merged[i+1].x})
			i++ // 跳过右边界，下一张卡从后面的峰开始
		}
	}
	if len(cards) == 0 {
		// 边缘峰法在卡面图案复杂时会检出几十个噪声峰导致配对失败；
		// 改用「卡片间隙是暗背景」的亮度暗谷法兜底（实测 1280×720 选人页 6 张卡）。
		cards = detectCardByValley(img, rx, ry, rw, rh)
	}
	logf("DelegationFlicker: auto-detected %d card columns (peaks=%d)", len(cards), len(merged))
	return cards
}

// detectCardByValley 用「卡片间隙比卡面暗」检测卡片边界。
// 对 ROI 内每列求 y 方向平均亮度并做 7 列滑动平均，取亮度 < 95 的局部极小值作为间隙，
// 相邻间隙之间即一张卡。间隙至少相距 90px。
func detectCardByValley(img image.Image, rx, ry, rw, rh int) [][]int {
	b := img.Bounds()
	y0, y1 := ry+rh/4, ry+rh*3/4
	if y0 < b.Min.Y { y0 = b.Min.Y }
	if y1 > b.Max.Y { y1 = b.Max.Y }
	const win = 3
	col := make([]float64, rw)
	for i := 0; i < rw; i++ {
		x := rx + i
		if x < b.Min.X || x >= b.Max.X { continue }
		sum := 0.0
		for y := y0; y < y1; y++ { sum += luma8(img, x, y) }
		col[i] = sum / float64(y1-y0)
	}
	// 滑动平均
	sm := make([]float64, rw)
	for i := 0; i < rw; i++ {
		s, n := 0.0, 0
		for j := i - win/2; j <= i+win/2; j++ {
			if j >= 0 && j < rw { s += col[j]; n++ }
		}
		sm[i] = s / float64(n)
	}
	type valley struct{ x int; v float64 }
	var cand []valley
	for i := win/2; i < rw-win/2; i++ {
		if sm[i] >= 95 { continue }
		isMin := true
		for j := i - win/2; j <= i+win/2; j++ {
			if sm[j] < sm[i] { isMin = false; break }
		}
		if isMin { cand = append(cand, valley{i, sm[i]}) }
	}
	sort.Slice(cand, func(i, j int) bool { return cand[i].v < cand[j].v })
	var gaps []int
	for _, c := range cand {
		tooClose := false
		for _, g := range gaps {
			if math.Abs(float64(c.x-g)) < 90 { tooClose = true; break }
		}
		if !tooClose { gaps = append(gaps, c.x) }
	}
	sort.Ints(gaps)
	var cards [][]int
	if len(gaps) >= 2 {
		// 第一张卡左边界取第一个间隙左侧的亮区起点
		left := 0
		for x := 0; x < gaps[0]; x++ {
			if sm[x] >= 95 { left = x; break }
		}
		cards = append(cards, []int{left, gaps[0] - 3})
		for i := 0; i+1 < len(gaps); i++ {
			cards = append(cards, []int{gaps[i] + 3, gaps[i+1] - 3})
		}
	}
	logf("DelegationFlicker: valley detection found %d cards (gaps=%v)", len(cards), gaps)
	return cards
}

func luma8(img image.Image, x, y int) float64 {
	b := img.Bounds()
	if x < b.Min.X || x >= b.Max.X || y < b.Min.Y || y >= b.Max.Y { return 0 }
	r, g, bl, _ := img.At(x, y).RGBA()
	return float64((r>>8)*299+(g>>8)*587+(bl>>8)*114)/1000.0
}

var _ = fmt.Sprintf // keep fmt import for future diagnostics
