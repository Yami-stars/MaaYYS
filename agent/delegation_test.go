package main

import (
	"image"
	"image/color"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// 达成率文案的判定规则：游戏满员后气泡只有「达成率>=100%」和「达成率80%~90%」这类区间两种形态。
// OCR 常在前面粘上无关数字（实测读到过「1达成率80%~90%」「2达成率>=100%」），所以不能简单地「含 100 就算达标」。
func TestRateEnough(t *testing.T) {
	cases := []struct {
		text string
		want bool
	}{
		{"达成率>=100%", true},
		{"2达成率>=100%", true},
		{"达成率≥100%", true},
		{"达成率>100%", true},
		{"达成率80%~90%", false},
		{"1达成率80%~90%", false},
		{"达成率90%~100%", false}, // 区间里含 100，但不能算达标
		{"达成率40%~50%", false},
		{"", false},
		{"简直是完美的阵容！", false},
	}
	for _, c := range cases {
		if got := rateEnough(c.text); got != c.want {
			t.Errorf("rateEnough(%q) = %v, want %v", c.text, got, c.want)
		}
	}
}

// 任务名粗筛：OCR 会把卡片上的「共5 / 50 / 福 / 光」也读出来，必须过滤掉，
// 否则系列委派检测会被噪声刷屏。
// 同一个式神可能有觉醒/皮肤多张半身像。只取第一张（默认皮肤）会漏掉游戏里显示觉醒皮肤的卡：
// 2026-12-04「鸟之护」第一张推荐就是座敷童子觉醒，结果点不动。
func TestLookupBustIndexesReturnsAllSkins(t *testing.T) {
	dir := t.TempDir()
	indexPath := filepath.Join(dir, "index.json")
	content := `[
		{"name":"座敷童子","path":"R/座敷童子/01_默认.png"},
		{"name":"座敷童子","path":"R/座敷童子/02_觉醒.png"},
		{"name":"童男","path":"R/童男/01_默认.png"}
	]`
	if err := os.WriteFile(indexPath, []byte(content), 0o644); err != nil {
		t.Fatal(err)
	}
	bustIndexCache = nil
	got := lookupBustIndexes(indexPath, "座敷童子")
	if len(got) != 2 {
		t.Fatalf("got %d templates, want 2: %v", len(got), got)
	}
	if !strings.Contains(got[0], "01_默认.png") || !strings.Contains(got[1], "02_觉醒.png") {
		t.Fatalf("unexpected template paths: %v", got)
	}
	if len(lookupBustIndexes(indexPath, "童男")) != 1 {
		t.Fatal("童男 should have one template")
	}
}

func TestLooksLikeTaskName(t *testing.T) {
	ok := []string{"鸟之护", "虫之印", "茶香满屋", "接送弥助", "捡到的宝石"}
	bad := []string{"共5", "50", "福", "4时58分", "A", "300"}
	for _, s := range ok {
		if !looksLikeTaskName(s) {
			t.Errorf("looksLikeTaskName(%q) = false, want true", s)
		}
	}
	for _, s := range bad {
		if looksLikeTaskName(s) {
			t.Errorf("looksLikeTaskName(%q) = true, want false", s)
		}
	}
}

// 每屏对齐：卡片条是惯性滚动的，翻页后网格会整体偏移（2026-12-07 实测 -64/-11/-44 像素）。
// 检测靠「满」徽标模板（每张卡完全相同），不是靠卡片内容——换页、换卡都不影响。
func fakeCardStrip(shift int) *image.RGBA {
	img := image.NewRGBA(image.Rect(0, 0, 1136, 640))
	lum := func(x, y int) uint8 {
		// 一块非周期的假徽标：伪随机纹理，避免周期性图案造成的匹配歧义。
		return uint8(40 + (x*37+y*91+17)%200)
	}
	for _, c := range [][2]int{{140, 244}, {260, 364}, {380, 484}, {500, 604}, {620, 724}, {740, 844}, {860, 964}} {
		x0 := c[0] + 2 + shift
		for y := 423; y < 446; y++ {
			for x := x0; x < x0+24 && x < 1136; x++ {
				if x < 0 {
					continue
				}
				// 用「相对徽标左上角」的坐标：每张卡的徽标必须完全一样。
				v := lum(x-x0, y-423)
				img.SetRGBA(x, y, color.RGBA{v, v, v, 255})
			}
		}
	}
	return img
}

func newTestDispatch() *dispatch {
	d := &dispatch{refW: 1136, refH: 640, sx: 1, sy: 1}
	d.p.Cards = [][]int{
		{140, 244}, {260, 364}, {380, 484}, {500, 604},
		{620, 724}, {740, 844}, {860, 964},
	}
	d.p.StripROI = []int{130, 420, 850, 145}
	d.initCardBase()
	return d
}

func TestDetectCardAnchorsFindsAllCards(t *testing.T) {
	d := newTestDispatch()
	img := fakeCardStrip(0)
	if n := d.harvestLandmarks(img, nil); n == 0 {
		t.Fatal("没裁到地标模板")
	}
	anchors := d.detectCardAnchors(img)
	if len(anchors) != 7 {
		t.Fatalf("got %v, want 7 个锚点", anchors)
	}
	// detectCardAnchors 返回的是卡左估计（锚点已从模板中心归一到卡左）。
	want := []int{140, 260, 380, 500, 620, 740, 860}
	for i := range want {
		if absInt(anchors[i]-want[i]) > 2 {
			t.Fatalf("anchors = %v, want ≈ %v", anchors, want)
		}
	}
}

func TestAlignCardsRecoversShift(t *testing.T) {
	d := newTestDispatch()
	base := fakeCardStrip(0)
	if n := d.harvestLandmarks(base, nil); n == 0 {
		t.Fatal("没裁到地标模板")
	}
	d.baseAnchors = d.detectCardAnchors(base)
	if len(d.baseAnchors) < 3 {
		t.Fatalf("基准锚点太少: %v", d.baseAnchors)
	}
	if got := d.alignCards(fakeCardStrip(54)); got != 54 {
		t.Fatalf("alignCards = %d, want 54", got)
	}
	if d.p.Cards[0][0] != 194 || d.p.Cards[0][1] != 298 {
		t.Fatalf("卡片网格没跟着平移: %v", d.p.Cards[0])
	}
	if got := d.alignCards(fakeCardStrip(-26)); got != -26 {
		t.Fatalf("alignCards = %d, want -26", got)
	}
	if d.p.Cards[6][0] != 834 {
		t.Fatalf("最后一列 = %d, want 834", d.p.Cards[6][0])
	}
}

func TestAlignCardsFallsBackToBaseWhenNoTemplate(t *testing.T) {
	d := newTestDispatch()
	d.baseAnchors = []int{154, 274, 394, 514}
	d.baseShift = 7
	d.setCardShift(42) // 上一屏留下的陈旧偏移
	// 没有模板（卡片既没有底条数字也没有满徽标）：一个锚点都找不到，
	// 必须退回基准网格，不能沿用上一屏的偏移。
	if got := d.alignCards(image.NewRGBA(image.Rect(0, 0, 1136, 640))); got != 7 {
		t.Fatalf("alignCards = %d, want 退回 7", got)
	}
	if d.p.Cards[0][0] != 147 {
		t.Fatalf("卡片网格没退回基准: %v", d.p.Cards[0])
	}
}

// fakeCardStripStyled 画一条带「品级配色」的假卡片条：style 不同 → 底条纹理不同，
// 模拟游戏里 N 白 / R 黄绿 / SSR 紫 的等级条，灰度 NCC 跨 style 只有 0.0x。
func fakeCardStripStyled(shift int, style func(int) int, sel int) *image.RGBA {
	img := image.NewRGBA(image.Rect(0, 0, 1136, 640))
	lum := func(s, x, y int) uint8 {
		return uint8(30 + (x*(37+s*13)+y*(91+s*29)+s*53)%190)
	}
	cards := [][2]int{{140, 244}, {260, 364}, {380, 484}, {500, 604}, {620, 724}, {740, 844}, {860, 964}}
	for ci, c := range cards {
		left := c[0] + shift
		s := style(ci)
		for y := 572; y < 596; y++ {
			for x := left + 4; x < left+98; x++ {
				if x < 0 || x >= 1136 {
					continue
				}
				v := lum(s, x-(left+4), y-572)
				img.SetRGBA(x, y, color.RGBA{v, v, v, 255})
			}
		}
		// 前 sel 张画已选卡的橙色「战」徽标（BadgeDX=40，BadgeY 495~550）。
		if ci < sel {
			for y := 500; y < 545; y++ {
				for x := left + 50; x < left+90; x++ {
					if x < 0 || x >= 1136 {
						continue
					}
					img.SetRGBA(x, y, color.RGBA{250, 118, 38, 255})
				}
			}
		}
	}
	return img
}

func TestHarvestLandmarksBuildsMultipleSets(t *testing.T) {
	d := newTestDispatch()
	// 卡池混了两个品级：一套模板只能覆盖一半，两套才能凑齐 7 个锚点。
	img := fakeCardStripStyled(0, func(ci int) int { return ci % 2 }, 0)
	if n := d.harvestLandmarks(img, nil); n < 2 {
		t.Fatalf("只建了 %d 套模板，want ≥2", n)
	}
	if n := len(d.landmarks); n > 4 {
		t.Fatalf("模板 %d 套，去重没生效（应该 2 套左右）", n)
	}
	anchors := d.detectCardAnchors(img)
	if len(anchors) != 7 {
		t.Fatalf("锚点 %v，want 7 个", anchors)
	}
	for i, want := range []int{140, 260, 380, 500, 620, 740, 860} {
		if absInt(anchors[i]-want) > 2 {
			t.Fatalf("anchors = %v, want ≈ %v", anchors, want)
		}
	}
}

func TestAlignCardsLearnsUnseenStyle(t *testing.T) {
	d := newTestDispatch()
	base := fakeCardStripStyled(0, func(int) int { return 0 }, 0)
	d.captureCardBase(base)
	if len(d.baseAnchors) < 3 {
		t.Fatalf("基准锚点太少: %v", d.baseAnchors)
	}
	before := len(d.landmarks)
	// 翻页后全是没见过的品级（style 1），并且偏了 40px：
	// 不补采模板就会退回基准偏移，点卡全部错位。
	// 允许 ±8px：补采时的网格是靠橙徽标相位摆正的，徽标起点本身有约 5px 的常量误差
	// （模板会把这 5px 一起带进去），对点卡（卡宽 104）没有影响。
	if got := d.alignCards(fakeCardStripStyled(40, func(int) int { return 1 }, 2)); absInt(got-40) > 8 {
		t.Fatalf("alignCards = %d, want 40±8（补采新外观后应能对齐）", got)
	}
	if len(d.landmarks) <= before {
		t.Fatalf("没有补采新模板：%d → %d", before, len(d.landmarks))
	}
	if absInt(d.p.Cards[0][0]-180) > 8 {
		t.Fatalf("卡片网格没跟着平移: %v", d.p.Cards[0])
	}
}
