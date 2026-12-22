package main

import (
	"image"
	"image/color"
	"math"
	"testing"
)

// 造一张测试图：背景暗，指定 x 列是亮边框。
func makeEdgeFrame(w, h int, brightXs []int, brightVal uint8) *image.RGBA {
	img := image.NewRGBA(image.Rect(0, 0, w, h))
	for y := 0; y < h; y++ {
		for x := 0; x < w; x++ {
			v := uint8(40)
			for _, bx := range brightXs {
				if x == bx {
					v = brightVal
				}
			}
			img.Set(x, y, color.RGBA{v, v, v, 255})
		}
	}
	return img
}

// TestColumnMedianLumaSync 验证核心判据：整列同步亮灭 -> 帧对 diff 大；
// 单帧局部动画（只有部分 y 变）-> diff 小。
func TestColumnMedianLumaSync(t *testing.T) {
	w, h := 200, 100
	const y0, y1 = 10, 90
	// 边框列 x=50：在两帧间从 40 亮到 220
	f1 := makeEdgeFrame(w, h, []int{50}, 40)
	f2 := makeEdgeFrame(w, h, []int{50}, 220)

	v1 := columnMedianLuma(f1, 50, y0, y1)
	v2 := columnMedianLuma(f2, 50, y0, y1)
	diff := math.Abs(v2 - v1)
	if diff < 150 {
		t.Fatalf("edge sync diff too small: %.1f (v1=%.1f v2=%.1f)", diff, v1, v2)
	}
	// 非边框列应无变化
	n1 := columnMedianLuma(f1, 80, y0, y1)
	n2 := columnMedianLuma(f2, 80, y0, y1)
	if math.Abs(n2-n1) > 1 {
		t.Fatalf("non-edge column changed: %.1f", math.Abs(n2-n1))
	}
}

// TestColumnMedianRejectsLocalAnimation 验证：只有少数 y 像素变化（卡面动画）
// 不会让中位数大幅跳变。
func TestColumnMedianRejectsLocalAnimation(t *testing.T) {
	w, h := 200, 100
	const y0, y1 = 10, 90
	f1 := makeEdgeFrame(w, h, nil, 40)
	f2 := makeEdgeFrame(w, h, nil, 40)
	// 只在 x=80 列的 10 个 y 像素变亮（局部动画）
	for y := 20; y < 30; y++ {
		f2.Set(80, y, color.RGBA{220, 220, 220, 255})
	}
	v1 := columnMedianLuma(f1, 80, y0, y1)
	v2 := columnMedianLuma(f2, 80, y0, y1)
	diff := math.Abs(v2 - v1)
	if diff > 5 {
		t.Fatalf("local animation should not move median much, got %.1f", diff)
	}
}

// TestFlickerPeakDetection 模拟实测序列：闪烁边 90↔240，静止边 ~100。
func TestFlickerPeakDetection(t *testing.T) {
	flickerSeq := []float64{90, 115, 160, 200, 240, 220, 178, 160, 100, 130, 180, 235}
	staticSeq := []float64{100, 101, 100, 102, 101, 100, 101, 100, 101, 100, 100, 101}

	peakOf := func(vals []float64) float64 {
		peak := 0.0
		for i := 0; i+flickerDefaultGap < len(vals); i++ {
			d := math.Abs(vals[i+flickerDefaultGap]-vals[i])
			if d > peak { peak = d }
		}
		return peak
	}
	fp := peakOf(flickerSeq)
	sp := peakOf(staticSeq)
	if fp < flickerDefaultThreshold {
		t.Fatalf("flicker seq peak %.1f below threshold %.1f", fp, flickerDefaultThreshold)
	}
	if sp >= flickerDefaultThreshold {
		t.Fatalf("static seq peak %.1f above threshold %.1f", sp, flickerDefaultThreshold)
	}
	t.Logf("flicker peak=%.1f static peak=%.1f threshold=%.1f", fp, sp, flickerDefaultThreshold)
}

// TestDetectCardColumns 验证自动检测等间距卡片的左右边框。
func TestDetectCardColumns(t *testing.T) {
	w, h := 800, 200
	rx, ry, rw, rh := 0, 40, 800, 120
	// 模拟 5 张卡，每张宽 120、间距 150，边框在 x=10,130,160,280,...
	bright := []int{10, 130, 160, 280, 310, 430, 460, 580}
	img := makeEdgeFrame(w, h, bright, 200)
	cards := detectCardColumns(img, rx, ry, rw, rh)
	if len(cards) < 3 {
		t.Fatalf("expected >=3 cards detected, got %d: %v", len(cards), cards)
	}
	t.Logf("detected %d cards: %v", len(cards), cards)
}

// TestDetectCardByValley 验证暗谷法兜底：卡面有图案、间隙是暗背景的布局。
// 这是 1280x720 真机选人页实测（6 张卡，间隙亮度 ~60，卡面 ~150）。
func TestDetectCardByValley(t *testing.T) {
	w, h := 1000, 200
	img := image.NewRGBA(image.Rect(0, 0, w, h))
	// 6 张卡：区间 [157,285],[288,412],[415,557],[560,692],[695,826],[829,963]
	cards := [][2]int{{157, 285}, {288, 412}, {415, 557}, {560, 692}, {695, 826}, {829, 963}}
	for y := 0; y < h; y++ {
		for x := 0; x < w; x++ {
			v := uint8(65) // 暗背景（间隙）
			for _, c := range cards {
				if x >= c[0] && x <= c[1] { v = 150; break } // 亮卡面
			}
			img.Set(x, y, color.RGBA{v, v, v, 255})
		}
	}
	got := detectCardByValley(img, 100, 40, 900, 120)
	if len(got) < 5 {
		t.Fatalf("valley detection expected >=5 cards, got %d: %v", len(got), got)
	}
	t.Logf("valley detected %d cards: %v", len(got), got)
}
