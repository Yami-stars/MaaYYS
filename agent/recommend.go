package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"image"
	"image/color"
	_ "image/jpeg"
	"image/png"
	"math"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"time"
	"unicode"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

// ───────────────────── 式神委派：推荐式神识别（读名字） ─────────────────────
//
// 选人页右上角有「使用推荐式神更容易达成任务」面板，4 个头像下方各写着一行名字
// （实测 2026-11-28，鲤鱼精 / 金鱼姬 / 海坊主 / 河童 4/4 可读）。
//
// 名字行在固定位置，所以直接截这一条 →（放大）→ OCR → 按式神名录切分。
// OCR 常把 4 个名字连成一行（"鲤鱼精金鱼姬海坊主河童"），用名录做分词即可还原。
//
// 与 DelegationFlicker 的分工：Flicker 靠边框闪烁定位并点选（会被动画/皮肤干扰），
// 本动作只负责「认出来是谁」，把结果写进日志，供排查与后续按名字选人使用。

const delegationRecommendName = "DelegationRecommend"

// rosterParam 接受 "a|b|c" 形式的字符串或字符串数组。
type rosterParam []string

// UnmarshalJSON 先按数组解析，失败再按字符串（用 | , ，分隔）解析。
func (r *rosterParam) UnmarshalJSON(data []byte) error {
	var list []string
	if err := json.Unmarshal(data, &list); err == nil {
		*r = rosterParam(list)
		return nil
	}
	var single string
	if err := json.Unmarshal(data, &single); err != nil {
		return err
	}
	*r = rosterParam(expandRoster([]string{single}))
	return nil
}

// ocrPiece 是一条 OCR 结果（按 x 排序后拼接）。
type ocrPiece struct {
	x    int
	text string
	sc   float64
}

var (
	errNoController    = errors.New("controller 不可用")
	errScreencapFailed = errors.New("截图 job 失败")
	errNoImage         = errors.New("截图缓存为空")
)

// recommendParams 是 pipeline 里 custom_action_param 的结构。
type recommendParams struct {
	// ROI 名字行的矩形（参考分辨率下的 x, y, w, h），必填。
	ROI []int `json:"roi"`
	// Ref 参考分辨率（默认 1280x720）。ROI 会按实际截图尺寸等比放大。
	Ref []int `json:"ref"`
	// Scale 裁剪后放大倍数（默认 2），小字号时提高 OCR 检出率。
	Scale int `json:"scale"`
	// Roster 合法式神名，用于切分连成一行的多个名字、纠正单字错识。
	// pipeline 里可以写字符串（用「|」或「,」分隔，更紧凑），也可以写数组。
	Roster rosterParam `json:"roster"`
	// MinScore OCR 置信度下限（默认 0.5）。
	MinScore float64 `json:"min_score"`
	// SaveDir 非空时把裁剪图与识别文本存到这里，便于校准。
	SaveDir string `json:"save_dir"`
	// Click 为 true 时，按识别出的名字在卡片条里找对应卡并点击（闪烁检测失败时的兜底）。
	Click bool `json:"click"`
	// StripROI 卡片条区域（参考分辨率坐标），Click 时必填。
	StripROI []int `json:"strip_roi"`
	// TemplateRoot 半身模板目录（image 下的相对路径，按式神名分子目录），默认「式神头像」。
	TemplateRoot string `json:"template_root"`
	// MinPoints 判定命中所需的最少特征点数（默认 15）。
	MinPoints int `json:"min_points"`
	// MaxClick 最多点几张（默认 6）。
	MaxClick int `json:"max_click"`
	// Names 直接给定式神名（跳过 OCR），仅用于调试/校准。
	Names rosterParam `json:"names"`
	// Images 按图片选式神：直接给模板图片路径（绝对路径，或 image 目录下的相对路径），
	// 跳过 OCR，在卡片条里找对应式神并点选。与 TemplateRoot+Names 二选一。
	// 配合 data/wiki_busts 的半身像（卡片构图）使用，实测比从立绘裁的模板准。
	Images []string `json:"images"`
	// TemplateWidth 按图片选人时，把模板缩到这个宽度（默认 150，按 1280 参考分辨率）。
	// 接近游戏卡片宽度(~121)时匹配框才收敛到单卡，过大则框会盖住多张卡、点击点漂移。
	TemplateWidth int `json:"template_width"`
	// GreenMask 把模板的透明区域当绿幕遮掉（默认 true）。
	// 半身像是 RGBA 透明底 PNG，不遮的话透明区会被 OpenCV 读成黑块、产生假特征点。
	GreenMask *bool `json:"green_mask"`
	// Cards 卡片左右边界（参考分辨率下、相对 strip_roi 左边），给了就不做自动分列。
	// 委派选人页是固定网格（1280×720 下 7 张卡，pitch 132.5、宽 127），
	// 自动分列在深色卡面（黑发）上会把卡内暗区当成间隙，所以正式流程用显式边界。
	Cards [][]int `json:"cards"`
	// Ratio 特征匹配的比值阈值（默认 0.75；越小越严）。
	Ratio float64 `json:"ratio"`
	// Detector 特征算法：SIFT（默认）/ AKAZE / ORB / BRISK。
	// 精度优先用 SIFT，速度优先可试 AKAZE/ORB。
	Detector string `json:"detector"`
	// Up 卡片放大倍数（默认 3）。卡片头像只有 ~70x90，放大后特征点才够。
	Up int `json:"up"`
	// Strategy 选人策略：card（默认，逐卡判命中）| name（整条按名字找一次）。
	Strategy string `json:"strategy"`
	// DryRun 为 true 时只做匹配、不点击（校准/计时用）。
	DryRun bool `json:"dry_run"`
	// Paging 为 true 时，一屏找不到就横向滑一页继续找（推荐式神常排在可见卡之外）。
	Paging bool `json:"paging"`
	// MaxPages 最多翻几页（默认 3，含第一屏；实测推荐式神通常在第 2~3 屏）。
	MaxPages int `json:"max_pages"`
	// PageSwipePx 每次横向拖动的距离（参考分辨率像素，默认 850）。
	PageSwipePx int `json:"page_swipe_px"`
	// PageSwipeMs 拖动时长（默认 500ms，太快会被当成甩动）。
	PageSwipeMs int `json:"page_swipe_ms"`
	// PageSettleMs 松手后等动画停下的时间（默认 900ms）。
	PageSettleMs int `json:"page_settle_ms"`
	// Restore 为 true 时收尾把卡片条滑回原位（默认 true）。
	Restore *bool `json:"restore"`
	// Hwnd 游戏窗口句柄（0 表示按 GameTitle 自动找），拖动卡片条要直接给窗口发消息。
	Hwnd uintptr `json:"hwnd"`
	// GameTitle 自动找窗口时的标题关键字（默认「阴阳师」）。
	GameTitle string `json:"game_title"`
	// DebugImage 非空时用这张本地图代替实时截图，仅用于离线校准（排查模板匹配用）。
	DebugImage string `json:"debug_image"`
}

// wantRestore 取 restore 的实际值（未配置时默认滑回原位）。
func (p recommendParams) wantRestore() bool {
	if p.Restore == nil {
		return true
	}
	return *p.Restore
}

// wantGreenMask 取 green_mask 的实际值。
// 未配置时默认开启：data/wiki_busts 的半身像是 RGBA 透明底 PNG，
// 不遮掉透明区的话 OpenCV 会当黑块读进去，产生大量假特征点。
func (p recommendParams) wantGreenMask() bool {
	if p.GreenMask == nil {
		return true
	}
	return *p.GreenMask
}

func actDelegationRecommend(ctx *maa.Context, arg *maa.CustomActionArg) (ok bool) {
	defer func() {
		if rec := recover(); rec != nil {
			logf("%s: panic: %v", delegationRecommendName, rec)
			ok = false
		}
	}()

	p, err := unmarshalParam[recommendParams](arg.CustomActionParam)
	if err != nil {
		return paramErr(delegationRecommendName, err)
	}
	// Names / Images 模式都不需要 OCR，也就不需要 roi；只有 OCR 模式才强制要求。
	if len(p.Names) == 0 && len(p.Images) == 0 && len(p.ROI) != 4 {
		logf("%s: roi 必须是 [x,y,w,h]", delegationRecommendName)
		return false
	}
	if p.Scale <= 0 {
		p.Scale = 2
	}
	if p.MinScore <= 0 {
		p.MinScore = 0.5
	}
	refW, refH := 1280, 720
	if len(p.Ref) == 2 && p.Ref[0] > 0 && p.Ref[1] > 0 {
		refW, refH = p.Ref[0], p.Ref[1]
	}

	p.Roster = expandRoster([]string(p.Roster))

	img, err := grabScreen(ctx)
	if err != nil {
		logf("%s: 截图失败: %v", delegationRecommendName, err)
		return false
	}
	if p.DebugImage != "" {
		if im2, e2 := loadPNG(p.DebugImage); e2 != nil {
			logf("%s: 读调试图失败: %v", delegationRecommendName, e2)
			return false
		} else {
			img = im2
			logf("%s: 用调试图代替截图：%s（%dx%d）", delegationRecommendName,
				p.DebugImage, img.Bounds().Dx(), img.Bounds().Dy())
		}
	}
	if len(p.Images) > 0 {
		logf("%s: 按图片选人，给定 %d 张：%s",
			delegationRecommendName, len(p.Images), strings.Join(p.Images, "、"))
		if len(p.StripROI) != 4 {
			logf("%s: images 模式必须给 strip_roi（卡片条区域）", delegationRecommendName)
			return false
		}
		if p.TemplateWidth <= 0 {
			p.TemplateWidth = 150
		}
		// 按图片走整条匹配：「裁小图再匹配」那条路在 Maa 里算不出特征点（见 grabScreen 注释），
		// 整条匹配 + 小模板的框能精确落在单卡上，实测点击点与卡中心差 < 10px。
		if p.Strategy == "" {
			p.Strategy = "name"
		}
		return clickTargets(ctx, img, targetsFromImages(p.Images, p.TemplateWidth), p)
	}
	if len(p.Names) > 0 {
		names := []string(p.Names)
		logf("%s: 使用指定名字 %s", delegationRecommendName, strings.Join(names, "、"))
		if !p.Click {
			return true
		}
		return clickByName(ctx, img, names, p)
	}

	b := img.Bounds()
	sx := float64(b.Dx()) / float64(refW)
	sy := float64(b.Dy()) / float64(refH)
	r := image.Rect(
		b.Min.X+int(float64(p.ROI[0])*sx),
		b.Min.Y+int(float64(p.ROI[1])*sy),
		b.Min.X+int(float64(p.ROI[0]+p.ROI[2])*sx),
		b.Min.Y+int(float64(p.ROI[1]+p.ROI[3])*sy),
	).Intersect(b)
	if r.Empty() {
		logf("%s: roi 超出截图范围 %v (图 %dx%d)", delegationRecommendName, p.ROI, b.Dx(), b.Dy())
		return false
	}

	crop := toRGBA(img, r)
	big := resizeBilinear(crop, crop.Bounds().Dx()*p.Scale, crop.Bounds().Dy()*p.Scale)
	if p.SaveDir != "" {
		saveDebugPNG(p.SaveDir, "recommend", big)
	}

	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeOCR,
		maa.OCRParam{
			ROI:       maa.NewTargetRect(maa.Rect{0, 0, big.Bounds().Dx(), big.Bounds().Dy()}),
			Threshold: 0.3,
		},
		big,
	)
	if err != nil {
		logf("%s: OCR 调用失败: %v", delegationRecommendName, err)
		return false
	}
	if detail == nil || detail.Results == nil {
		logf("%s: OCR 无结果", delegationRecommendName)
		return false
	}

	var pieces []ocrPiece
	for _, res := range detail.Results.All {
		ocr, ok := res.AsOCR()
		if !ok || ocr == nil {
			continue
		}
		if ocr.Score < p.MinScore {
			continue
		}
		t := cleanNameText(ocr.Text)
		if t == "" {
			continue
		}
		pieces = append(pieces, ocrPiece{x: ocr.Box.X(), text: t, sc: ocr.Score})
	}
	sort.Slice(pieces, func(i, j int) bool { return pieces[i].x < pieces[j].x })

	names := assembleNames(pieces2texts(pieces), []string(p.Roster))
	if p.SaveDir != "" {
		saveDebugText(p.SaveDir, "recommend", pieces2texts(pieces), names)
	}
	if len(names) == 0 {
		logf("%s: 未能识别出式神名（OCR: %v）", delegationRecommendName, pieces2texts(pieces))
		return false
	}
	logf("%s: 推荐式神 %s（%d 个）", delegationRecommendName, strings.Join(names, "、"), len(names))

	if !p.Click {
		return true
	}
	if len(p.StripROI) != 4 {
		logf("%s: click=true 但没给 strip_roi", delegationRecommendName)
		return false
	}
	return clickByName(ctx, img, names, p)
}

// pickTarget 是「要在卡片条里找的一个目标」：日志用的标签 + 一组模板文件路径。
//
// 两种来源最终都归一到这里：
//   - 按名字：label = 式神名，templates = templateFiles(template_root, name)；
//   - 按图片：label = 图片文件名，templates = 该图片本身。
type pickTarget struct {
	label     string
	templates []string
}

// targetsFromNames 把式神名列表展开成模板路径（库内约定见 templateFiles）。
func targetsFromNames(root string, names []string) []pickTarget {
	out := make([]pickTarget, 0, len(names))
	for _, name := range names {
		out = append(out, pickTarget{label: name, templates: templateFiles(root, name)})
	}
	return out
}

// targetsFromImages 把图片路径列表直接当成模板（「按图片选式神」）。
//
// 会先把过大的图缩到 targetW 宽：游戏卡片只有 ~121×169，模板尺寸接近卡片时
// 匹配框才收敛到单卡；拿 832×903 的原图去匹配，投影框会盖住好几张卡，
// 框中心根本落不到目标卡上（2026-12-01 实测 w190 就开始退化，w150 最好）。
func targetsFromImages(images []string, targetW int) []pickTarget {
	out := make([]pickTarget, 0, len(images))
	for _, p := range images {
		tpl := p
		if scaled, err := prepareTemplate(p, targetW); err != nil {
			logf("%s: 模板缩放失败（用原图）：%s: %v", delegationRecommendName, p, err)
		} else {
			tpl = scaled
		}
		out = append(out, pickTarget{label: filepath.Base(p), templates: []string{tpl}})
	}
	return out
}

// prepareTemplate 把模板图缩到 targetW 宽，写进临时目录并返回路径。
// 已经不超过 targetW 的原图直接返回，不做无谓的重采样。
func prepareTemplate(path string, targetW int) (string, error) {
	if targetW <= 0 {
		return path, nil
	}
	f, err := os.Open(path)
	if err != nil {
		return path, err
	}
	defer f.Close()
	src, _, err := image.Decode(f)
	if err != nil {
		return path, err
	}
	b := src.Bounds()
	if b.Dx() <= targetW || b.Dx() == 0 {
		return path, nil
	}
	h := b.Dy() * targetW / b.Dx()
	if h < 1 {
		h = 1
	}
	small := resizeBilinear(toRGBA(src, b), targetW, h)
	out := filepath.Join(os.TempDir(), fmt.Sprintf("maayys_tpl_%d_%d.png", os.Getpid(), time.Now().UnixNano()))
	of, err := os.Create(out)
	if err != nil {
		return path, err
	}
	defer of.Close()
	if err := png.Encode(of, small); err != nil {
		return path, err
	}
	return out, nil
}

// clickByName 按名字在卡片条里找出对应卡片并点击（推荐式神的兜底选人）。
//
// 卡片上没有名字文字，所以用「半身模板」找该式神：
// FeatureMatch 对取景/缩放不敏感，实测在委派推荐栏能稳定认出 4/4。
// 两种策略（strategy）：
//   - card（默认）：逐卡裁切放大后判命中，命中即点。判定准，但调用次数 = 卡数；
//   - name：整条卡片条只截一次，按「一个式神一次」找，命中框中心即该卡。调用次数 = 名字数。
func clickByName(ctx *maa.Context, img image.Image, names []string, p recommendParams) bool {
	if p.TemplateRoot == "" {
		p.TemplateRoot = "式神头像"
	}
	return clickTargets(ctx, img, targetsFromNames(p.TemplateRoot, names), p)
}

// clickTargets 是选人内核：给定一组目标（名字或图片），在卡片条里逐个找出来点选。
func clickTargets(ctx *maa.Context, img image.Image, targets []pickTarget, p recommendParams) bool {
	if len(targets) == 0 {
		logf("%s: 没有可找的目标", delegationRecommendName)
		return false
	}
	if p.MinPoints <= 0 {
		p.MinPoints = 15
	}
	if p.MaxClick <= 0 {
		p.MaxClick = 6
	}
	if p.Ratio <= 0 {
		p.Ratio = 0.75
	}
	if p.Up <= 0 {
		p.Up = 3
	}
	det := maa.FeatureMatchMethodSIFT
	if s := strings.ToUpper(strings.TrimSpace(p.Detector)); s != "" {
		det = maa.FeatureMatchDetector(s)
	}
	if strings.EqualFold(p.Strategy, "name") {
		return clickByStripName(ctx, img, targets, p, det)
	}
	return clickByCard(ctx, img, targets, p, det)
}

// refSize 取参考分辨率（默认 1280×720）。
func refSize(p recommendParams) (int, int) {
	if len(p.Ref) == 2 && p.Ref[0] > 0 && p.Ref[1] > 0 {
		return p.Ref[0], p.Ref[1]
	}
	return 1280, 720
}

// stripRect 把 strip_roi（参考分辨率坐标）换算到当前截图的像素矩形。
func stripRect(img image.Image, p recommendParams) (image.Rectangle, bool) {
	b := img.Bounds()
	refW, refH := refSize(p)
	sx := float64(b.Dx()) / float64(refW)
	sy := float64(b.Dy()) / float64(refH)
	rx := int(float64(p.StripROI[0]) * sx)
	ry := int(float64(p.StripROI[1]) * sy)
	rw := int(float64(p.StripROI[2]) * sx)
	rh := int(float64(p.StripROI[3]) * sy)
	if rx+rw > b.Max.X {
		rw = b.Max.X - rx
	}
	if ry+rh > b.Max.Y {
		rh = b.Max.Y - ry
	}
	if rw <= 0 || rh <= 0 {
		return image.Rectangle{}, false
	}
	return image.Rect(rx, ry, rx+rw, ry+rh), true
}

// clickByCard 逐卡裁切 → 放大 → 与剩余推荐名字一起做特征匹配，命中就点该卡中心。
//
// 卡片条是横向滚动的，推荐式神经常不在一屏里（实测这一页 7 张卡一个推荐都没有），
// 所以支持 paging：向左滑一页、重新截图、再扫，直到 4 个名字都点齐或用完页数；
// 收尾按同样的页数滑回去，避免把游戏界面留在别的位置。
func clickByCard(ctx *maa.Context, img image.Image, targets []pickTarget, p recommendParams, det maa.FeatureMatchDetector) bool {
	t0 := time.Now()
	remaining := append([]pickTarget(nil), targets...)
	pages := 1
	if p.Paging {
		pages = p.MaxPages
		if pages <= 0 {
			pages = 3
		}
	}

	clicked := 0
	swiped := 0
	settle := p.PageSettleMs
	if settle <= 0 {
		settle = 900
	}
	if p.Paging {
		// 先滚回最前：上一次运行/滑动可能把卡片条留在中间，直接往后翻会漏掉前面的卡。
		img = scrollToStart(ctx, img, p, settle)
	}
	for page := 0; page < pages; page++ {
		if page > 0 {
			if !swipeRow(ctx, img, p, false) {
				logf("%s: 卡片条翻页失败，停止翻页", delegationRecommendName)
				break
			}
			swiped++
			time.Sleep(time.Duration(settle) * time.Millisecond)
			next, err := grabScreen(ctx)
			if err != nil {
				logf("%s: 翻页后截图失败: %v", delegationRecommendName, err)
				break
			}
			img = next
		}
		if page > 0 {
			logf("%s: 第 %d 页（还剩 %d 个没点：%s）",
				delegationRecommendName, page+1, len(remaining), strings.Join(targetLabels(remaining), "、"))
		}
		n := scanPage(ctx, img, &remaining, p, det, page+1)
		clicked += n
		if len(remaining) == 0 || clicked >= p.MaxClick {
			break
		}
	}

	// 复位：滑回卡片条最前面（不再匹配，纯粹为了界面干净、下次从第一屏开始）。
	if p.Paging && swiped > 0 && p.wantRestore() {
		img = scrollToStart(ctx, img, p, settle)
		logf("%s: 已滑回卡片条最前", delegationRecommendName)
	}
	logf("%s: 逐卡点选完成 %d/%d（%d 页），总耗时 %d ms",
		delegationRecommendName, clicked, len(targets), swiped+1, time.Since(t0).Milliseconds())
	return clicked > 0
}

// scanPage 扫一屏卡片：逐卡匹配剩余的目标，命中就认领该目标并点击。
//
// 认领（identify）是必要的：点一下是「选中」，再点一下会「取消」，
// 所以同一张卡/同一个目标绝不能被点第二次 —— 认领后从 remaining 里摘掉。
func scanPage(ctx *maa.Context, img image.Image, remaining *[]pickTarget, p recommendParams, det maa.FeatureMatchDetector, page int) int {
	strip, ok := stripRect(img, p)
	if !ok {
		logf("%s: strip_roi 超出画面", delegationRecommendName)
		return 0
	}
	b := img.Bounds()
	rx, ry, rw, rh := strip.Min.X, strip.Min.Y, strip.Dx(), strip.Dy()

	// 卡片列：优先用参数给定的边界（参考分辨率坐标），否则自动分列。
	refW, _ := refSize(p)
	scx := float64(b.Dx()) / float64(refW)
	cols := make([][]int, 0, len(p.Cards))
	for _, c := range p.Cards {
		if len(c) != 2 {
			continue
		}
		cols = append(cols, []int{int(float64(c[0]) * scx), int(float64(c[1]) * scx)})
	}
	if len(cols) == 0 {
		cols = detectCardColumns(img, rx, ry, rw, rh)
	}
	if len(cols) == 0 {
		logf("%s: 卡片条分列失败", delegationRecommendName)
		return 0
	}
	if len(*remaining) == 0 {
		return 0
	}
	logf("%s: 第 %d 页 %dx%d，卡片条 roi=%d,%d,%d,%d，%d 列（%s 放大 %d 倍）",
		delegationRecommendName, page, b.Dx(), b.Dy(), rx, ry, rw, rh, len(cols), det, p.Up)
	if p.SaveDir != "" {
		saveDebugPNG(p.SaveDir, fmt.Sprintf("page%d", page), img)
	}

	// 一次识别判一张卡：模板给「所有还没点到的目标」，命中说明该卡是其中之一。
	tpls := make(maa.StringList, 0, 32)
	for _, t := range *remaining {
		tpls = append(tpls, t.templates...)
	}
	logf("%s: %d 个目标 → %d 条候选模板（不存在的会被 Maa 跳过）",
		delegationRecommendName, len(*remaining), len(tpls))

	// 整条只裁切+放大一次，逐卡仅改 ROI。反过来（逐卡裁小图再传给 Maa）
	// 实测匹配不出任何特征点，见 grabScreen 的注释。
	stripCrop := toRGBA(img, strip)
	big := resizeBilinear(stripCrop, stripCrop.Bounds().Dx()*p.Up, stripCrop.Bounds().Dy()*p.Up)
	if p.SaveDir != "" {
		saveDebugPNG(p.SaveDir, fmt.Sprintf("page%d_strip", page), big)
	}

	cy := int32(ry + rh/2)
	clicked := 0
	for _, c := range cols {
		if len(*remaining) == 0 || clicked >= p.MaxClick {
			break
		}
		if c[1] <= c[0] {
			continue
		}
		pad := 3
		x0 := (c[0] + pad) * p.Up
		x1 := (c[1] - pad) * p.Up
		y0 := pad * p.Up
		y1 := (rh - pad) * p.Up
		if x1 <= x0 || y1 <= y0 {
			continue
		}
		roi := maa.Rect{x0, y0, x1 - x0, y1 - y0}
		cs := time.Now()
		points, hit := matchCardROI(ctx, big, roi, tpls, p, det)
		if !hit {
			logf("%s: 卡片 x=%d 未命中（%d 点，%d ms）",
				delegationRecommendName, rx+c[0], points, time.Since(cs).Milliseconds())
			continue
		}

		// 认领：逐个名字单独匹配这张卡。必须点名成功才点 —— 多模板合并匹配的 Count
		// 会把几张弱匹配叠起来（实测 16 点但单名字全是 0 点），直接点会点错式神。
		tgt, best := identifyCard(ctx, big, roi, *remaining, p, det)
		if tgt.label == "" || best < p.MinPoints {
			logf("%s: 卡片 x=%d 合并命中 %d 点，但点不出是谁（最强 %d 点），跳过",
				delegationRecommendName, rx+c[0], points, best)
			continue
		}
		*remaining = removeTarget(*remaining, tgt)
		cx := int32(rx + (c[0]+c[1])/2)
		if p.DryRun {
			clicked++
			logf("%s: [dry] 卡片 x=%d → %s（%d 点，认领 %d 点，%d ms）",
				delegationRecommendName, rx+c[0], tgt.label, points, best, time.Since(cs).Milliseconds())
			continue
		}
		if tap(ctx, cx, cy) {
			clicked++
			logf("%s: 卡片 x=%d → %s（%d 点），已点选 (%d,%d)，用时 %d ms",
				delegationRecommendName, rx+c[0], tgt.label, points, cx, cy, time.Since(cs).Milliseconds())
			time.Sleep(200 * time.Millisecond)
		}
	}
	return clicked
}


// resolveColumns 算出卡片列的左右边界（相对卡片条左边，截图像素）。
// 优先用参数里给的 cards 边界，没给就自动分列。
func resolveColumns(img image.Image, p recommendParams) [][]int {
	if len(p.Cards) > 0 {
		refW, _ := refSize(p)
		scx := float64(img.Bounds().Dx()) / float64(refW)
		cols := make([][]int, 0, len(p.Cards))
		for _, c := range p.Cards {
			if len(c) != 2 {
				continue
			}
			cols = append(cols, []int{int(float64(c[0]) * scx), int(float64(c[1]) * scx)})
		}
		if len(cols) > 0 {
			return cols
		}
	}
	return detectCardColumns(img, 0, 0, img.Bounds().Dx(), img.Bounds().Dy())
}

// snapToColumn 把匹配框吸附到「与它重叠最多」的那一列，返回该列中心的 x（相对卡片条左边）。
// 没有可用列时退回框中心。
func snapToColumn(cols [][]int, stripW int, boxX0, boxX1 float64) int {
	if boxX1 <= boxX0 {
		return int((boxX0 + boxX1) / 2)
	}
	bestOv := 0.0
	bestCenter := int((boxX0 + boxX1) / 2)
	for _, c := range cols {
		if len(c) != 2 || c[1] <= c[0] {
			continue
		}
		lo := math.Max(boxX0, float64(c[0]))
		hi := math.Min(boxX1, float64(c[1]))
		ov := hi - lo
		if ov > bestOv {
			bestOv = ov
			bestCenter = (c[0] + c[1]) / 2
		}
	}
	if bestCenter < 0 {
		bestCenter = 0
	}
	if bestCenter >= stripW {
		bestCenter = stripW - 1
	}
	return bestCenter
}

// matchCard 在放大后的卡片图上，用一整套模板判「是不是要找的目标之一」。
func matchCard(ctx *maa.Context, big image.Image, tpls maa.StringList, p recommendParams, det maa.FeatureMatchDetector) (int, bool) {
	return matchCardROI(ctx, big, maa.Rect{0, 0, big.Bounds().Dx(), big.Bounds().Dy()}, tpls, p, det)
}

// matchCardROI 在给定 ROI 内做特征匹配。ROI 是相对传入图像的像素坐标，
// 这样整条卡片条只需裁切/放大一次，逐卡只改 ROI —— 避免「自己裁小图再传」
// 那条路径（实测传内存小图匹配不出特征点，见 grabScreen 的注释）。
func matchCardROI(ctx *maa.Context, big image.Image, roi maa.Rect, tpls maa.StringList, p recommendParams, det maa.FeatureMatchDetector) (int, bool) {
	detail, err := ctx.RunRecognitionDirect(
		maa.RecognitionTypeFeatureMatch,
		maa.FeatureMatchParam{
			ROI:       maa.NewTargetRect(roi),
			Template:  tpls,
			Count:     p.MinPoints,
			Ratio:     p.Ratio,
			Detector:  det,
			GreenMask: p.wantGreenMask(),
		},
		big,
	)
	if err != nil {
		logf("%s: 特征匹配失败: %v", delegationRecommendName, err)
		return 0, false
	}
	points := 0
	if detail != nil && detail.Results != nil && detail.Results.Best != nil {
		if fm, okf := detail.Results.Best.AsFeatureMatch(); okf && fm != nil {
			points = fm.Count
		}
	}
	return points, detail != nil && detail.Hit && points >= p.MinPoints
}

// identifyCard 在已命中的卡片上，逐个目标判一遍，返回分数最高的目标。
// 只在命中卡上调用（最多 4 次），代价可控；换来的是「点过的目标不会被再点」（再点会取消选中）。
func identifyCard(ctx *maa.Context, big image.Image, roi maa.Rect, targets []pickTarget, p recommendParams, det maa.FeatureMatchDetector) (pickTarget, int) {
	best, bestPoints := pickTarget{}, 0
	for _, t := range targets {
		points, hit := matchCardROI(ctx, big, roi, maa.StringList(t.templates), p, det)
		if hit && points > bestPoints {
			best, bestPoints = t, points
		}
	}
	return best, bestPoints
}

// removeTarget 从列表里摘掉一个目标（保持顺序）。
func removeTarget(list []pickTarget, tgt pickTarget) []pickTarget {
	out := list[:0]
	for _, t := range list {
		if t.label != tgt.label || len(t.templates) != len(tgt.templates) {
			out = append(out, t)
		}
	}
	return out
}

// targetLabels 取目标标签列表（日志用）。
func targetLabels(list []pickTarget) []string {
	out := make([]string, 0, len(list))
	for _, t := range list {
		out = append(out, t.label)
	}
	return out
}

// scrollToStart 一直向右拖，直到卡片条纹丝不动（说明已经在最前面）。
//
// 为什么不能「翻了几页就往回拖几页」：滚动是有惯性的，来回拖同样的距离不会精确回到原位，
// 累积几次之后第一屏就不是第一屏了（实测复现过）。所以用「拖到不动为止」来对齐起点。
func scrollToStart(ctx *maa.Context, img image.Image, p recommendParams, settle int) image.Image {
	strip, ok := stripRect(img, p)
	if !ok {
		return img
	}
	for i := 0; i < 8; i++ {
		before := toRGBA(img, strip)
		if !swipeRow(ctx, img, p, true) {
			return img
		}
		time.Sleep(time.Duration(settle) * time.Millisecond)
		next, err := grabScreen(ctx)
		if err != nil {
			logf("%s: 回滚截图失败: %v", delegationRecommendName, err)
			return img
		}
		after := toRGBA(next, strip)
		diff := meanAbsDiff(before, after)
		img = next
		logf("%s: 回滚第 %d 次，卡片条变化 %.1f", delegationRecommendName, i+1, diff)
		if diff < 2.0 {
			return img
		}
	}
	return img
}

// meanAbsDiff 两张同尺寸图的平均灰度差（判断「画面有没有动」）。
func meanAbsDiff(a, b *image.RGBA) float64 {
	w, h := a.Bounds().Dx(), a.Bounds().Dy()
	if w == 0 || h == 0 || b.Bounds().Dx() != w || b.Bounds().Dy() != h {
		return math.MaxFloat64
	}
	sum := 0.0
	n := 0
	for y := 0; y < h; y += 2 {
		for x := 0; x < w; x += 2 {
			ar, ag, ab, _ := a.At(x, y).RGBA()
			br, bg, bb, _ := b.At(x, y).RGBA()
			al := 0.299*float64(ar>>8) + 0.587*float64(ag>>8) + 0.114*float64(ab>>8)
			bl := 0.299*float64(br>>8) + 0.587*float64(bg>>8) + 0.114*float64(bb>>8)
			sum += math.Abs(al - bl)
			n++
		}
	}
	if n == 0 {
		return math.MaxFloat64
	}
	return sum / float64(n)
}

// swipeRow 横向拖动卡片条：back=false 看后面的卡（向左拖），back=true 滑回前面（向右拖）。
//
// 不能直接用 controller.PostSwipe / PostTouch*：这套消息在这款游戏上完全不生效
// （实测拖完卡片条一个像素都没动），所以直接给游戏窗口发 WM_MOUSEMOVE 序列（见 drag_windows.go）。
// 这里做的是「截图坐标 → 窗口客户区坐标」的换算。
func swipeRow(ctx *maa.Context, img image.Image, p recommendParams, back bool) bool {
	strip, ok := stripRect(img, p)
	if !ok {
		return false
	}
	hwnd := p.Hwnd
	if hwnd == 0 {
		title := p.GameTitle
		if title == "" {
			title = "阴阳师"
		}
		hwnd = findGameWindow(title)
		if hwnd == 0 {
			logf("%s: 找不到标题含「%s」的游戏窗口，没法拖动卡片条", delegationRecommendName, title)
			return false
		}
	}
	cw, chh := clientSize(hwnd)
	iw, ih := img.Bounds().Dx(), img.Bounds().Dy()
	if cw <= 0 || chh <= 0 || iw <= 0 || ih <= 0 {
		return false
	}

	dx := p.PageSwipePx
	if dx <= 0 {
		dx = 850
	}
	refW, refH := refSize(p)
	// 拖动距离按参考分辨率给，先换成截图像素，再换成客户区像素。
	span := int(float64(dx) * float64(iw) / float64(refW))
	if maxSpan := strip.Dx() - 40; span > maxSpan {
		span = maxSpan
	}
	x1 := strip.Max.X - 25
	x2 := x1 - span
	if back {
		x1, x2 = x2, x1
	}
	cy := strip.Min.Y + strip.Dy()/2

	toClientX := func(x int) int { return x * cw / iw }
	toClientY := func(y int) int { return y * chh / ih }
	ms := p.PageSwipeMs
	if ms <= 0 {
		ms = 500
	}
	const steps = 24
	stepMs := ms / steps
	if stepMs < 8 {
		stepMs = 8
	}
	okDrag := dragClient(hwnd,
		toClientX(x1), toClientY(cy),
		toClientX(x2), toClientY(cy),
		steps, stepMs)
	if !okDrag {
		logf("%s: 拖动卡片条失败（窗口 %d，客户区 %dx%d）", delegationRecommendName, hwnd, cw, chh)
	}
	_ = refH
	return okDrag
}

// clickByStripName 卡片条只截一次，按名字逐个做特征匹配，命中框中心即该卡。
//
// 比逐卡省掉「重复抽取模板特征」：模板特征数不再乘卡数（7 卡 × 4 个名字的模板
// 从 119 次降到 17 次），实测把兜底从 ~70 秒压到几秒。
func clickByStripName(ctx *maa.Context, img image.Image, targets []pickTarget, p recommendParams, det maa.FeatureMatchDetector) bool {
	t0 := time.Now()
	remaining := append([]pickTarget(nil), targets...)
	pages := 1
	if p.Paging {
		pages = p.MaxPages
		if pages <= 0 {
			pages = 3
		}
	}
	settle := p.PageSettleMs
	if settle <= 0 {
		settle = 900
	}
	if p.Paging {
		// 先滚回最前，否则上次运行可能把卡片条留在中间，把前面的卡漏掉。
		img = scrollToStart(ctx, img, p, settle)
	}
	clicked, swiped := 0, 0
	for page := 0; page < pages; page++ {
		if page > 0 {
			if !swipeRow(ctx, img, p, false) {
				logf("%s: 卡片条翻页失败，停止翻页", delegationRecommendName)
				break
			}
			swiped++
			time.Sleep(time.Duration(settle) * time.Millisecond)
			next, err := grabScreen(ctx)
			if err != nil {
				logf("%s: 翻页后截图失败: %v", delegationRecommendName, err)
				break
			}
			img = next
			logf("%s: 第 %d 页（还剩 %d 个没找到：%s）", delegationRecommendName,
				page+1, len(remaining), strings.Join(targetLabels(remaining), "、"))
		}
		clicked += scanStripPage(ctx, img, &remaining, p, det)
		if len(remaining) == 0 || clicked >= p.MaxClick {
			break
		}
	}
	if p.Paging && swiped > 0 && p.wantRestore() {
		img = scrollToStart(ctx, img, p, settle)
		logf("%s: 已滑回卡片条最前", delegationRecommendName)
	}
	logf("%s: 按目标点选完成 %d/%d（%d 页），总耗时 %d ms",
		delegationRecommendName, clicked, len(targets), swiped+1, time.Since(t0).Milliseconds())
	return clicked > 0
}

// scanStripPage 扫一屏：整条卡片条只裁一次，逐个目标做特征匹配，命中就点匹配框中心。
//
// 为什么不逐卡裁小图：Maa 的 FeatureMatch 对「自己裁出来的小图」算不出特征点
// （同一张图存盘再读回来却正常），整条匹配反而稳定。模板缩到 ~150 宽后，
// 匹配框就收敛到单张卡，框中心即卡片中心。
func scanStripPage(ctx *maa.Context, img image.Image, remaining *[]pickTarget, p recommendParams, det maa.FeatureMatchDetector) int {
	strip, ok := stripRect(img, p)
	if !ok {
		logf("%s: strip_roi 超出画面", delegationRecommendName)
		return 0
	}
	if len(*remaining) == 0 {
		return 0
	}
	crop := toRGBA(img, strip)
	cw, ch := crop.Bounds().Dx(), crop.Bounds().Dy()
	big := resizeBilinear(crop, cw*p.Up, ch*p.Up)
	logf("%s: 卡片条 %dx%d → %dx%d（策略 name，%s 放大 %d 倍，%d 个目标）",
		delegationRecommendName, cw, ch, big.Bounds().Dx(), big.Bounds().Dy(), det, p.Up, len(*remaining))
	if p.SaveDir != "" {
		saveDebugPNG(p.SaveDir, "strip", big)
	}

	// 卡片列（用于把匹配框吸附到具体某张卡）
	cols := resolveColumns(img, p)
	clicked := 0
	// 卡片横向中心确定后，纵向取条带中心点击（条带本身已裁到卡片高度）。
	cy := int32(strip.Min.Y + strip.Dy()/2)
	cardW := float64(strip.Dy()) * 0.72 // 卡片宽高比约 121:169
	for _, tgt := range append([]pickTarget(nil), *remaining...) {
		if clicked >= p.MaxClick {
			break
		}
		cs := time.Now()
		detail, err := ctx.RunRecognitionDirect(
			maa.RecognitionTypeFeatureMatch,
			maa.FeatureMatchParam{
				ROI:       maa.NewTargetRect(maa.Rect{0, 0, big.Bounds().Dx(), big.Bounds().Dy()}),
				Template:  maa.StringList(tgt.templates),
				Count:     p.MinPoints,
				Ratio:     p.Ratio,
				Detector:  det,
				GreenMask: p.wantGreenMask(),
			},
			big,
		)
		if err != nil {
			logf("%s: %s 特征匹配失败: %v", delegationRecommendName, tgt.label, err)
			continue
		}
		points, box := 0, maa.Rect{}
		if detail != nil && detail.Results != nil && detail.Results.Best != nil {
			if fm, okf := detail.Results.Best.AsFeatureMatch(); okf && fm != nil {
				points, box = fm.Count, fm.Box
			}
		}
		if detail == nil || !detail.Hit || points < p.MinPoints {
			logf("%s: %s 未命中（%d 点，%d ms）", delegationRecommendName, tgt.label, points, time.Since(cs).Milliseconds())
			continue
		}
		// 框宽校验：模板缩得合适时框 ≈ 一张卡；框过宽说明匹配糊了，
		// 点框中心会落到旁边的卡上（实测大模板会盖住 5 张卡，达摩之间还会互相误匹配）。
		if bw := float64(box.Width()) / float64(p.Up); bw > cardW*2.2 {
			logf("%s: %s 命中 %d 点但框宽 %.0fpx 过大（单卡约 %.0fpx），跳过以免点错",
				delegationRecommendName, tgt.label, points, bw, cardW)
			continue
		}
		*remaining = removeTarget(*remaining, tgt)
		// box 是放大图坐标；先缩回卡片条坐标，再吸附到「重叠最多的那一列」。
		// 不能直接点框中心：Maa 的 box 是所有匹配点的外接框（含离群点），
		// 实测能偏出 70px、落进两张卡之间的缝里（2026-12-01）。
		boxX0 := float64(box.X()) / float64(p.Up)
		boxX1 := float64(box.X()+box.Width()) / float64(p.Up)
		cx := int32(strip.Min.X + snapToColumn(cols, strip.Dx(), boxX0, boxX1))
		if p.DryRun {
			clicked++
			logf("%s: [dry] %s 命中 %d 点，框 x=%d w=%d，点击点 (%d,%d)，%d ms",
				delegationRecommendName, tgt.label, points, box.X()/p.Up, box.Width()/p.Up, cx, cy, time.Since(cs).Milliseconds())
			continue
		}
		if tap(ctx, cx, cy) {
			clicked++
			logf("%s: %s 命中 %d 点，已点选 (%d,%d)，%d ms",
				delegationRecommendName, tgt.label, points, cx, cy, time.Since(cs).Milliseconds())
			time.Sleep(200 * time.Millisecond)
		}
	}
	return clicked
}

// templateFiles 把一个式神名展开成若干候选模板文件路径。
//
// 踩过的坑：Maa 的 FeatureMatch **不认目录**（给目录静默不命中），只认具体文件；
// 而文件名有好几套约定（觉醒前/觉醒后、{名}.jpg + {名}觉醒.jpg、只有 {名}.jpg、
// 以及官方头像 {名}.png），所以这里把候选路径全给出来，存在几张就用几张
// （不存在的路径 Maa 会跳过）。
func templateFiles(root, name string) []string {
	cand := []string{
		name + "觉醒前.jpg",
		"觉醒前.jpg",
		name + "觉醒后.jpg",
		"觉醒后.jpg",
		name + ".jpg",
		name + "觉醒.jpg",
		name + ".png",
		name + "_s.png",
	}
	out := make([]string, 0, len(cand))
	for _, f := range cand {
		out = append(out, root+"/"+name+"/"+f)
	}
	return out
}

// pieces2texts 取 OCR 片段文本（已按 x 排序）。
func pieces2texts(ps []ocrPiece) []string {
	out := make([]string, 0, len(ps))
	for _, p := range ps {
		out = append(out, p.text)
	}
	return out
}

// assembleNames 把若干段 OCR 文本还原成式神名列表。
//
// 分支：
//  1. 每段本身就是名录里的名字 → 直接用（检测框切开了）；
//  2. 段数少于 4 且拼起来能切成名录名字 → 用名录分词（OCR 常连成一行）；
//  3. 都不行时，逐段做单字纠错后返回。
func assembleNames(texts []string, roster []string) []string {
	var valid []string
	for _, t := range texts {
		t = cleanNameText(t)
		if t == "" || !hasNameRune(t) {
			continue
		}
		valid = append(valid, t)
	}
	if len(valid) == 0 {
		return nil
	}

	set := make(map[string]struct{}, len(roster))
	maxLen := 0
	for _, n := range roster {
		n = strings.TrimSpace(n)
		if n == "" {
			continue
		}
		set[n] = struct{}{}
		if l := len([]rune(n)); l > maxLen {
			maxLen = l
		}
	}

	// 1) 已经是名录名字
	allKnown := len(set) > 0
	direct := make([]string, 0, len(valid))
	for _, t := range valid {
		if _, ok := set[t]; ok {
			direct = append(direct, t)
		} else {
			allKnown = false
		}
	}
	if allKnown && len(direct) > 0 {
		return direct
	}

	// 2) 连成一行 → 名录分词
	joined := strings.Join(valid, "")
	if segs, ok := segmentNames(joined, set, maxLen); ok && len(segs) > 0 {
		return segs
	}

	// 3) 兜底：单字纠错，保留原文
	out := make([]string, 0, len(valid))
	for _, t := range valid {
		out = append(out, fixName(t, roster))
	}
	return out
}

// expandRoster 兼容「一个元素里用 | 或 , 分隔」的写法，并去掉空项与重复。
func expandRoster(in []string) []string {
	out := make([]string, 0, len(in))
	seen := make(map[string]struct{}, len(in))
	for _, item := range in {
		parts := []string{item}
		if strings.ContainsAny(item, "|,，") {
			parts = strings.FieldsFunc(item, func(r rune) bool {
				return r == '|' || r == ',' || r == '，'
			})
		}
		for _, part := range parts {
			part = strings.TrimSpace(part)
			if part == "" {
				continue
			}
			if _, ok := seen[part]; ok {
				continue
			}
			seen[part] = struct{}{}
			out = append(out, part)
		}
	}
	return out
}

// hasNameRune 判断字符串里是否有真正可当名字的字符（排除只剩「·」的情况）。
func hasNameRune(s string) bool {
	for _, r := range s {
		if unicode.Is(unicode.Han, r) || unicode.IsLetter(r) || unicode.IsDigit(r) {
			return true
		}
	}
	return false
}

// segmentNames 用名录把 text 完整切分成若干名字（尽量少段）。
// 精确切分失败时退一步允许「同长度、只差一个字」的模糊匹配。
func segmentNames(text string, set map[string]struct{}, maxLen int) ([]string, bool) {
	rs := []rune(text)
	n := len(rs)
	if n == 0 || maxLen <= 0 {
		return nil, false
	}
	byLen := make(map[int][]string)
	for name := range set {
		l := len([]rune(name))
		byLen[l] = append(byLen[l], name)
	}

	for _, fuzzy := range []bool{false, true} {
		const inf = 1 << 30
		best := make([]int, n+1)
		prev := make([]int, n+1)
		sel := make([]string, n+1)
		for i := range best {
			best[i] = inf
			prev[i] = -1
		}
		best[0] = 0
		for i := 0; i < n; i++ {
			if best[i] == inf {
				continue
			}
			for l := 1; l <= maxLen && i+l <= n; l++ {
				seg := string(rs[i : i+l])
				if _, ok := set[seg]; !ok {
					if !fuzzy {
						continue
					}
					seg = matchOneEdit(seg, byLen[l])
					if seg == "" {
						continue
					}
				}
				if best[i]+1 < best[i+l] {
					best[i+l] = best[i] + 1
					prev[i+l] = i
					sel[i+l] = seg
				}
			}
		}
		if best[n] == inf {
			continue
		}
		out := make([]string, 0, best[n])
		for i := n; i > 0; i = prev[i] {
			out = append(out, sel[i])
		}
		for l, r := 0, len(out)-1; l < r; l, r = l+1, r-1 {
			out[l], out[r] = out[r], out[l]
		}
		return out, true
	}
	return nil, false
}

// matchOneEdit 在候选里找和 s 长度相同、只差一个字的第一个名字。
func matchOneEdit(s string, candidates []string) string {
	rs := []rune(s)
	for _, c := range candidates {
		cr := []rune(c)
		if len(cr) != len(rs) {
			continue
		}
		diff := 0
		for i := range rs {
			if rs[i] != cr[i] {
				diff++
				if diff > 1 {
					break
				}
			}
		}
		if diff <= 1 {
			return c
		}
	}
	return ""
}

// fixName 单段文本的单字纠错（名录里同长度的唯一近似项）。
func fixName(t string, roster []string) string {
	if t == "" || len(roster) == 0 {
		return t
	}
	set := make(map[string]struct{}, len(roster))
	byLen := make(map[int][]string)
	for _, n := range roster {
		n = strings.TrimSpace(n)
		if n == "" {
			continue
		}
		set[n] = struct{}{}
		l := len([]rune(n))
		byLen[l] = append(byLen[l], n)
	}
	if _, ok := set[t]; ok {
		return t
	}
	if m := matchOneEdit(t, byLen[len([]rune(t))]); m != "" {
		return m
	}
	return t
}

// cleanNameText 去掉空白与标点，只留中英文数字（OCR 会在名字间插空格/逗号）。
func cleanNameText(s string) string {
	var b strings.Builder
	for _, r := range s {
		switch {
		case unicode.Is(unicode.Han, r), unicode.IsLetter(r), unicode.IsDigit(r):
			b.WriteRune(r)
		case r == '·':
			b.WriteRune(r)
		}
	}
	return b.String()
}

// grabScreen 截一帧并复制成独立图像（CacheImage 的内存会被下一帧覆盖）。
//
// 额外做一次 PNG 编解码：CacheImage 返回的缓冲可能是共享/预乘 alpha 的，
// 直接交给 FeatureMatch 会算出 0 个特征点（同一画面存盘再读回来却能匹配 40 点，
// 2026-12-01 实测）。编码再解码后是干净的 RGBA，匹配恢复正常，代价约几毫秒。
func grabScreen(ctx *maa.Context) (*image.RGBA, error) {
	ctrl := controllerOf(ctx)
	if ctrl == nil {
		return nil, errNoController
	}
	job, err := ctrl.PostScreencap()
	if err != nil {
		return nil, err
	}
	if !job.Wait().Success() {
		return nil, errScreencapFailed
	}
	raw, err := ctrl.CacheImage()
	if err != nil {
		return nil, err
	}
	if raw == nil {
		return nil, errNoImage
	}
	im := toRGBA(raw, raw.Bounds())
	// 只记一次「截图 vs 客户区」尺寸比（诊断用，不参与坐标换算，见 util.go）。
	logScreenScale(im)

	var buf bytes.Buffer
	if encErr := png.Encode(&buf, im); encErr != nil {
		return im, nil
	}
	decoded, decErr := png.Decode(&buf)
	if decErr != nil {
		return im, nil
	}
	return toRGBA(decoded, decoded.Bounds()), nil
}

// reencode 把内存图像经 PNG 往返一次，得到「干净的」RGBA（离线校准结论：
// 同一张图存盘再读回来能被 FeatureMatch 匹配，直接传内存对象却是 0 点）。
func reencode(im *image.RGBA) *image.RGBA {
	var buf bytes.Buffer
	if err := png.Encode(&buf, im); err != nil {
		return im
	}
	dec, err := png.Decode(&buf)
	if err != nil {
		return im
	}
	return toRGBA(dec, dec.Bounds())
}

// loadPNG 读一张本地 PNG 供离线校准（debug_image）。
func loadPNG(path string) (*image.RGBA, error) {
	f, err := os.Open(path)
	if err != nil {
		return nil, err
	}
	defer f.Close()
	im, err := png.Decode(f)
	if err != nil {
		return nil, err
	}
	return toRGBA(im, im.Bounds()), nil
}

// toRGBA 把任意图像复制到独立 RGBA 缓冲（子图也支持）。
func toRGBA(src image.Image, r image.Rectangle) *image.RGBA {
	r = r.Intersect(src.Bounds())
	dst := image.NewRGBA(image.Rect(0, 0, r.Dx(), r.Dy()))
	for y := 0; y < r.Dy(); y++ {
		for x := 0; x < r.Dx(); x++ {
			dst.Set(x, y, src.At(r.Min.X+x, r.Min.Y+y))
		}
	}
	return dst
}

// resizeBilinear 双线性放大（只放大不缩小），给小字号 OCR 更好的检出条件。
func resizeBilinear(src *image.RGBA, w, h int) *image.RGBA {
	sw, sh := src.Bounds().Dx(), src.Bounds().Dy()
	if w <= 0 || h <= 0 || sw == 0 || sh == 0 {
		return src
	}
	dst := image.NewRGBA(image.Rect(0, 0, w, h))
	xr := float64(sw) / float64(w)
	yr := float64(sh) / float64(h)
	for y := 0; y < h; y++ {
		fy := (float64(y)+0.5)*yr - 0.5
		y0 := int(math.Floor(fy))
		if y0 < 0 {
			y0 = 0
		}
		y1 := y0 + 1
		if y1 >= sh {
			y1 = sh - 1
		}
		wy := fy - float64(y0)
		if wy < 0 {
			wy = 0
		}
		for x := 0; x < w; x++ {
			fx := (float64(x)+0.5)*xr - 0.5
			x0 := int(math.Floor(fx))
			if x0 < 0 {
				x0 = 0
			}
			x1 := x0 + 1
			if x1 >= sw {
				x1 = sw - 1
			}
			wx := fx - float64(x0)
			if wx < 0 {
				wx = 0
			}
			r00, g00, b00, _ := src.At(x0, y0).RGBA()
			r10, g10, b10, _ := src.At(x1, y0).RGBA()
			r01, g01, b01, _ := src.At(x0, y1).RGBA()
			r11, g11, b11, _ := src.At(x1, y1).RGBA()
			mix := func(v00, v10, v01, v11 uint32) uint8 {
				top := float64(v00)*(1-wx) + float64(v10)*wx
				bot := float64(v01)*(1-wx) + float64(v11)*wx
				return uint8(math.Round((top*(1-wy) + bot*wy) / 257))
			}
			dst.SetRGBA(x, y, color.RGBA{
				R: mix(r00, r10, r01, r11),
				G: mix(g00, g10, g01, g11),
				B: mix(b00, b10, b01, b11),
				// alpha 固定不透明：CacheImage 的图像 alpha 可能是 0（预乘/未初始化），
				// 原样带下去会让 Maa 的 FeatureMatch 算出 0 个特征点（2026-12-01 实测：
				// 同一张图存成 PNG 再读回来能匹配 28 点，走 resizeBilinear 就 0 点）。
				A: 255,
			})
		}
	}
	return dst
}

// saveDebugPNG 存一张调试图（目录不存在会创建），失败只记日志。
func saveDebugPNG(dir, prefix string, img image.Image) {
	if dir == "" {
		return
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return
	}
	name := filepath.Join(dir, prefix+"_"+time.Now().Format("20060102_150405")+".png")
	f, err := os.Create(name)
	if err != nil {
		return
	}
	defer f.Close()
	if err := png.Encode(f, img); err != nil {
		logf("saveDebugPNG: %v", err)
		return
	}
	logf("DelegationRecommend: 调试图 -> %s", name)
}

// saveDebugText 存一份 OCR 原文与切分结果。
func saveDebugText(dir, prefix string, texts, names []string) {
	if dir == "" {
		return
	}
	if err := os.MkdirAll(dir, 0o755); err != nil {
		return
	}
	name := filepath.Join(dir, prefix+"_"+time.Now().Format("20060102_150405")+".txt")
	body := "ocr: " + strings.Join(texts, " | ") + "\nnames: " + strings.Join(names, "、") + "\n"
	_ = os.WriteFile(name, []byte(body), 0o644)
}
