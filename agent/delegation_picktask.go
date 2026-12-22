// 式神委派「找委派」：在委派列表里上下拖动翻页，OCR 任务名，
// 命中系列委派（鸟之羽 / 虫之印）就在日志里报出来，并按名字点开目标任务。
//
// 列表是**竖向可拖动**的（不是滚动条），所以翻页只能靠「按住往上拖」——
// 与卡片条拖动同一套 PostMessage 手势（见 drag_windows.go）。
package main

import (
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const delegationPickTaskName = "DelegationPickTask"

type pickTaskParams struct {
	Ref    []int `json:"ref"`
	ListROI []int `json:"list_roi"`
	// ScrollFrom / ScrollTo 列表上下拖动的起止点（ref 坐标）。
	ScrollFrom []int `json:"scroll_from"`
	ScrollTo   []int `json:"scroll_to"`
	MaxPages   int   `json:"max_pages"`
	// Target 要找的委派名（留空表示只扫描不点）。
	Target string `json:"target"`
	// Series 系列名 → 该系列所有委派名（任一命中即报系列）。
	Series map[string][]string `json:"series"`
	// SeriesLog 只报这些系列（默认鸟之羽/虫之印都报）。
	SeriesLog []string `json:"series_log"`
	// Click 是否点开 Target（false 只报日志）。
	Click bool `json:"click"`
	Hwnd  uintptr `json:"hwnd"`
	// ScrollSteps/ScrollStepMS 拖动步数。
	ScrollSteps  int `json:"scroll_steps"`
	ScrollStepMS int `json:"scroll_step_ms"`
	// SettleMs 拖动后等待列表停稳。
	SettleMs int `json:"settle_ms"`
	DryRun   bool `json:"dry_run"`
}

// actDelegationPickTask 扫描委派列表，报系列委派并（可选）点开目标任务。
func actDelegationPickTask(ctx *maa.Context, arg *maa.CustomActionArg) (ok bool) {
	p, err := unmarshalParam[pickTaskParams](arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", delegationPickTaskName, err)
		return false
	}
	if len(p.Ref) != 2 || p.Ref[0] <= 0 {
		p.Ref = []int{1136, 640}
	}
	if len(p.ListROI) != 4 {
		p.ListROI = []int{830, 90, 265, 550}
	}
	if len(p.ScrollFrom) != 2 {
		p.ScrollFrom = []int{955, 520}
	}
	if len(p.ScrollTo) != 2 {
		p.ScrollTo = []int{955, 220}
	}
	if p.MaxPages <= 0 {
		p.MaxPages = 4
	}
	if p.ScrollSteps <= 0 {
		p.ScrollSteps = 26
	}
	if p.ScrollStepMS <= 0 {
		p.ScrollStepMS = 12
	}
	if p.SettleMs <= 0 {
		p.SettleMs = 700
	}
	if len(p.SeriesLog) == 0 {
		p.SeriesLog = []string{"鸟之羽", "虫之印"}
	}

	hwnd := p.Hwnd
	if hwnd == 0 {
		hwnd = findGameWindow("阴阳师")
	}
	if !ensureWindow(hwnd) {
		logf("%s: 游戏窗口不可用，请先把窗口还原", delegationPickTaskName)
		return false
	}

	img, err := grabScreen(ctx)
	if err != nil {
		logf("%s: 截图失败: %v", delegationPickTaskName, err)
		return false
	}
	ox, oy, sx, sy := contentScale(img, p.Ref[0], p.Ref[1])
	cw, ch := clientSize(hwnd)
	logf("%s: 截图 %dx%d，内容区缩放 %.3f，客户区 %dx%d", delegationPickTaskName,
		img.Bounds().Dx(), img.Bounds().Dy(), sx, cw, ch)

	reported := map[string]bool{}
	prevNames := ""
	for page := 0; page < p.MaxPages; page++ {
		roi := maa.Rect{
			ox + int(float64(p.ListROI[0])*sx), oy + int(float64(p.ListROI[1])*sy),
			int(float64(p.ListROI[2]) * sx), int(float64(p.ListROI[3]) * sy),
		}
		detail, ocrErr := ctx.RunRecognitionDirect(
			maa.RecognitionTypeOCR,
			maa.OCRParam{ROI: maa.NewTargetRect(roi), Threshold: 0.3, OrderBy: maa.OCROrderByVertical},
			img,
		)
		if ocrErr != nil {
			logf("%s: OCR 失败: %v", delegationPickTaskName, ocrErr)
			return false
		}

		names := []string{}
		var targetBox *maa.Rect
		if detail != nil && detail.Results != nil {
			for _, res := range detail.Results.All {
				ocr, okOCR := res.AsOCR()
				if !okOCR || ocr == nil {
					continue
				}
				t := strings.TrimSpace(ocr.Text)
				if !looksLikeTaskName(t) {
					continue // 跳过纯数字/单字图标标签等噪声
				}
				names = append(names, t)
				if p.Target != "" && t == p.Target {
					box := ocr.Box
					targetBox = &box
				}
			}
		}
		logf("%s: 第 %d 页识别到 %d 个任务名：%s", delegationPickTaskName, page+1, len(names), strings.Join(names, "、"))

		// 系列委派：任意一个成员名出现就报一次
		for _, series := range p.SeriesLog {
			if reported[series] {
				continue
			}
			members := p.Series[series]
			if len(members) == 0 {
				continue
			}
			for _, n := range names {
				if containsAny(n, members) {
					reported[series] = true
					logf("%s: 检测到系列委派【%s】", delegationPickTaskName, series)
					break
				}
			}
		}

		if targetBox != nil {
			// 直接点名字本身：名字是卡片的一部分，命中区够大；往左偏移容易落到卡与卡的缝里
			cx := targetBox.X() + targetBox.Width()/2
			cy := targetBox.Y() + targetBox.Height()/2
			logf("%s: 找到委派「%s」@(%d,%d)", delegationPickTaskName, p.Target, cx, cy)
			if p.DryRun || !p.Click {
				return true
			}
			if !tap(ctx, int32(cx), int32(cy)) {
				logf("%s: 点击委派失败", delegationPickTaskName)
				return false
			}
			time.Sleep(1200 * time.Millisecond)
			return true
		}

		// 一整页都没变化 → 已经到底，不用再拖
		cur := strings.Join(names, "|")
		if cur == prevNames {
			logf("%s: 第 %d 页与上一页相同，列表到底", delegationPickTaskName, page+1)
			break
		}
		prevNames = cur

		if page == p.MaxPages-1 {
			break
		}
		// 往下翻：按住列表往上拖
		if !dragRefCoord(hwnd, cw, ch, p.Ref, p.ScrollFrom, p.ScrollTo, p.ScrollSteps, p.ScrollStepMS) {
			logf("%s: 列表拖动失败", delegationPickTaskName)
			break
		}
		time.Sleep(time.Duration(p.SettleMs) * time.Millisecond)
		next, gErr := grabScreen(ctx)
		if gErr != nil {
			break
		}
		img = next
	}

	if p.Target != "" {
		logf("%s: %d 页内没有找到委派「%s」", delegationPickTaskName, p.MaxPages, p.Target)
	}
	return false
}

// looksLikeTaskName 粗筛任务是名字：≥2 个字、含中文、不含时间格式。
// OCR 会把「共5 / 50 / 福 / 光」这类图标上的小字也读出来，不过滤会把日志刷满。
func looksLikeTaskName(t string) bool {
	r := []rune(t)
	if len(r) < 2 {
		return false
	}
	if strings.ContainsAny(t, "时分秒%") {
		return false
	}
	cjk := 0
	for _, c := range r {
		if c >= 0x4E00 && c <= 0x9FFF {
			cjk++
		}
	}
	return cjk >= 2
}

func containsAny(s string, subs []string) bool {
	for _, sub := range subs {
		if sub != "" && strings.Contains(s, sub) {
			return true
		}
	}
	return false
}

// dragRefCoord 把 ref 坐标换算成客户区坐标后拖动。
func dragRefCoord(hwnd uintptr, cw, ch int, ref []int, from, to []int, steps, stepMs int) bool {
	if hwnd == 0 || cw <= 0 || ch <= 0 || len(ref) != 2 {
		return false
	}
	rx := float64(cw) / float64(ref[0])
	ry := float64(ch) / float64(ref[1])
	return dragClient(hwnd,
		int(float64(from[0])*rx), int(float64(from[1])*ry),
		int(float64(to[0])*rx), int(float64(to[1])*ry),
		steps, stepMs)
}
