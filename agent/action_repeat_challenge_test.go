package main

import (
	"strings"
	"testing"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

func TestRepeatChallengeParamsDefaultsAndAliases(t *testing.T) {
	// 管线原样参数（自动御魂-设置次数）
	p, err := parseRepeatChallengeParams(`{"expected_number": 2, "start_repeat": true}`)
	if err != nil {
		t.Fatalf("解析失败: %v", err)
	}
	if p.ExpectedNumber != 2 || !p.StartRepeat {
		t.Fatalf("期望 expected=2 start=true，got %d/%v", p.ExpectedNumber, p.StartRepeat)
	}
	if len(p.Ref) != 2 || p.Ref[0] != defaultActRefW || p.Ref[1] != defaultActRefH {
		t.Fatalf("ref 默认值不对: %v", p.Ref)
	}
	if len(p.CountROI) != 4 || p.ConfirmTxt != "确定|确认" || p.SwitchToggle != "on_start" {
		t.Fatalf("默认几何/文案不对: %+v", p)
	}
	if p.Verify == nil || !*p.Verify {
		t.Fatal("verify 默认应为 true")
	}

	// 别名：count_target / is_repeat
	p2, err := parseRepeatChallengeParams(`{"count_target": 10, "is_repeat": true}`)
	if err != nil {
		t.Fatalf("别名解析失败: %v", err)
	}
	if p2.ExpectedNumber != 10 || !p2.StartRepeat {
		t.Fatalf("别名未生效: %+v", p2)
	}

	// 缺少/非正次数必须报错
	for _, raw := range []string{``, `{}`, `{"expected_number": 0}`, `{"expected_number": -3}`} {
		if _, err := parseRepeatChallengeParams(raw); err == nil {
			t.Fatalf("%q 应报错", raw)
		}
	}
	if _, err := parseRepeatChallengeParams(`{"expected_number": 1, "switch_toggle": "bogus"}`); err == nil {
		t.Fatal("非法 switch_toggle 应报错")
	}
}

func TestExtractFirstNumber(t *testing.T) {
	cases := []struct {
		in   string
		want int
		ok   bool
	}{
		{"10", 10, true},
		{"当前次数：25", 25, true},
		{"自动次数 8 次", 8, true},
		{"１０", 10, true}, // 全角数字
		{"自动次数", 0, false},
		{"", 0, false},
	}
	for _, c := range cases {
		got, ok := extractFirstNumber(c.in)
		if ok != c.ok || (ok && got != c.want) {
			t.Fatalf("extractFirstNumber(%q) = %d,%v，want %d,%v", c.in, got, ok, c.want, c.ok)
		}
	}
}

func TestPlanDigitTaps(t *testing.T) {
	lines := []ocrItem{
		{Text: "1", Box: maa.Rect{10, 10, 20, 20}},
		{Text: "2", Box: maa.Rect{40, 10, 20, 20}},
		{Text: "0", Box: maa.Rect{100, 10, 20, 20}},
		{Text: "确定", Box: maa.Rect{200, 100, 50, 20}},
		{Text: "7 ", Box: maa.Rect{70, 40, 20, 20}},
		{Text: "12", Box: maa.Rect{100, 40, 30, 20}}, // 连读不应被当成单个数字键
	}
	taps, err := planDigitTaps(102, lines)
	if err != nil {
		t.Fatalf("planDigitTaps(102): %v", err)
	}
	if len(taps) != 3 || taps[0].Text != "1" || taps[1].Text != "0" || taps[2].Text != "2" {
		t.Fatalf("点击顺序不对: %+v", taps)
	}
	if taps[0].Box.X() != 10 || taps[2].Box.X() != 40 {
		t.Fatalf("数字键坐标取错: %+v", taps)
	}
	if _, err := planDigitTaps(5, lines); err == nil {
		t.Fatal("缺少数字键 5 应报错")
	}
	if _, err := planDigitTaps(0, lines); err == nil {
		t.Fatal("target=0 应报错")
	}
}

func TestFindConfirmLine(t *testing.T) {
	lines := []ocrItem{
		{Text: "取消", Box: maa.Rect{10, 10, 20, 20}},
		{Text: "确 定", Box: maa.Rect{50, 10, 20, 20}},
	}
	got, ok := findConfirmLine(lines, "确定|确认")
	if !ok || got.Text != "确 定" {
		t.Fatalf("应命中「确 定」: %+v %v", got, ok)
	}
	if _, ok := findConfirmLine(lines, "确认|完成"); ok {
		t.Fatal("不应命中")
	}
}

func TestShouldClickSwitch(t *testing.T) {
	cases := []struct {
		mode  string
		start bool
		want  bool
	}{
		{"on_start", true, true},
		{"on_start", false, false},
		{"always", false, true},
		{"never", true, false},
	}
	for _, c := range cases {
		if got := shouldClickSwitch(c.mode, c.start); got != c.want {
			t.Fatalf("shouldClickSwitch(%s,%v)=%v want %v", c.mode, c.start, got, c.want)
		}
	}
}

func TestNormalizeOCRText(t *testing.T) {
	got := normalizeOCRText(" 战斗 胜利　获得的经验增加１００％ \n")
	want := "战斗胜利获得的经验增加100%"
	if got != want {
		t.Fatalf("normalizeOCRText = %q, want %q", got, want)
	}
	if !strings.Contains(got, "经验增加100%") {
		t.Fatalf("归一化结果不好用: %q", got)
	}
}
