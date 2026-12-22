package main

// 战斗/日常类自定义动作用到的最小 UI 工具集。
//
// 这批动作（A1：次数设置、加成开关，后续预设/队伍切换等）都遵循同一套坐标约定：
//   - 参数字段（roi / 坐标）用「参考分辨率」量取，默认 1278×720（本机 Maa 截图空间）；
//   - 运行时用 contentScale() 把参考坐标映射到当前截图的**有效画面区域**，
//     再交给 tap() 下发（Maa 内部负责截图坐标 → 客户区坐标的换算）。
//
// 2026-12-18 A1 第 1 批：先落 RepeatChallengeNTimes / BonusToggleAction 共用部分。

import (
	"image"
	"strings"
	"time"
	"unicode"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const (
	defaultActRefW = 1278
	defaultActRefH = 720
)

// actScene 是一帧截图 + 参考坐标到截图坐标的映射。
type actScene struct {
	img    *image.RGBA
	ox, oy int
	sx, sy float64
}

// grabActScene 截当前画面并计算坐标映射。
func grabActScene(ctx *maa.Context, ref []int) (*actScene, error) {
	img, err := grabScreen(ctx)
	if err != nil {
		return nil, err
	}
	rw, rh := defaultActRefW, defaultActRefH
	if len(ref) == 2 && ref[0] > 0 && ref[1] > 0 {
		rw, rh = ref[0], ref[1]
	}
	ox, oy, sx, sy := contentScale(img, rw, rh)
	if sx <= 0 || sy <= 0 {
		sx, sy = float64(img.Bounds().Dx())/float64(rw), float64(img.Bounds().Dy())/float64(rh)
	}
	return &actScene{img: img, ox: ox, oy: oy, sx: sx, sy: sy}, nil
}

// rect 把参考坐标 [x,y,w,h] 换算成截图坐标并裁剪到画面内。
func (s *actScene) rect(v []int) maa.Rect {
	if len(v) != 4 {
		return maa.Rect{}
	}
	b := s.img.Bounds()
	x0 := s.ox + int(float64(v[0])*s.sx)
	y0 := s.oy + int(float64(v[1])*s.sy)
	w := int(float64(v[2]) * s.sx)
	h := int(float64(v[3]) * s.sy)
	if x0 < 0 {
		x0 = 0
	}
	if y0 < 0 {
		y0 = 0
	}
	if x0 > b.Dx() {
		x0 = b.Dx()
	}
	if y0 > b.Dy() {
		y0 = b.Dy()
	}
	if x0+w > b.Dx() {
		w = b.Dx() - x0
	}
	if y0+h > b.Dy() {
		h = b.Dy() - y0
	}
	if w < 0 {
		w = 0
	}
	if h < 0 {
		h = 0
	}
	return maa.Rect{x0, y0, w, h}
}

// center 返回参考坐标区域中心的截图坐标。
func (s *actScene) center(v []int) (int32, int32) {
	if len(v) != 4 {
		return 0, 0
	}
	cx := s.ox + int(float64(v[0]+v[2]/2)*s.sx)
	cy := s.oy + int(float64(v[1]+v[3]/2)*s.sy)
	return int32(cx), int32(cy)
}

// ocrItem 是一次 OCR 命中的最小信息（文本 + 截图坐标框 + 置信度）。
type ocrItem struct {
	Text  string
	Box   maa.Rect
	Score float64
}

// ocrRect 在给定截图坐标矩形内做一次 OCR（阈值默认 0.3，与现有动作保持一致）。
func ocrRect(ctx *maa.Context, img *image.RGBA, r maa.Rect, threshold float64) ([]ocrItem, bool) {
	if img == nil || r.Width() <= 0 || r.Height() <= 0 {
		return nil, false
	}
	if threshold <= 0 {
		threshold = 0.3
	}
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{ROI: maa.NewTargetRect(r), Threshold: threshold},
		img,
	)
	if err != nil || detail == nil || detail.Results == nil {
		return nil, false
	}
	out := make([]ocrItem, 0, len(detail.Results.All))
	for _, res := range detail.Results.All {
		ocr, ok := res.AsOCR()
		if !ok || ocr == nil {
			continue
		}
		out = append(out, ocrItem{Text: ocr.Text, Box: ocr.Box, Score: ocr.Score})
	}
	return out, true
}

// ocrScene 在 actScene 上按参考坐标 ROI 做 OCR。
func ocrScene(ctx *maa.Context, s *actScene, roi []int, threshold float64) ([]ocrItem, bool) {
	if s == nil {
		return nil, false
	}
	r := s.rect(roi)
	return ocrRect(ctx, s.img, r, threshold)
}

// sleepMS 睡 ms 毫秒（<=0 不睡）。
func sleepMS(ms int) {
	if ms > 0 {
		time.Sleep(time.Duration(ms) * time.Millisecond)
	}
}

// joinOCRText 把一组 OCR 结果按顺序拼成一行（用于读数字/短语）。
func joinOCRText(lines []ocrItem) string {
	var sb strings.Builder
	for _, l := range lines {
		sb.WriteString(l.Text)
	}
	return sb.String()
}

// normalizeOCRText 统一 OCR 文本：全角数字/％转半角，去掉所有空白。
// 面板文案经常被识别成「经验增加 50％」或带换行，匹配前统一走这里。
func normalizeOCRText(s string) string {
	var sb strings.Builder
	for _, r := range s {
		switch {
		case r >= '０' && r <= '９':
			r = r - '０' + '0'
		case r == '％':
			r = '%'
		case unicode.IsSpace(r):
			continue
		}
		sb.WriteRune(r)
	}
	return sb.String()
}
