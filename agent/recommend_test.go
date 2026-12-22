package main

import (
	"strings"
	"testing"
)

// 真实名录里的一小撮，够覆盖「连成一行要切分」的场景。
var testRoster = []string{
	"鲤鱼精", "金鱼姬", "海坊主", "河童",
	"鬼切", "大天狗", "玉藻前", "不知火",
	"天剑韧心鬼切", "鬼王酒吞童子", "云间不见岳",
	"灯笼鬼", "提灯小僧", "赤舌", "盗墓小鬼", "寄生魂",
}

func TestAssembleNamesMergedLine(t *testing.T) {
	// OCR 常把 4 个名字连成一行（2026-11-28 实测原文）
	got := assembleNames([]string{"鲤鱼精金鱼姬海坊主河童"}, testRoster)
	want := []string{"鲤鱼精", "金鱼姬", "海坊主", "河童"}
	if strings.Join(got, "|") != strings.Join(want, "|") {
		t.Fatalf("merged line: got %v want %v", got, want)
	}
}

func TestAssembleNamesMergedWithLongNames(t *testing.T) {
	got := assembleNames([]string{"天剑韧心鬼切鬼王酒吞童子"}, testRoster)
	want := []string{"天剑韧心鬼切", "鬼王酒吞童子"}
	if strings.Join(got, "|") != strings.Join(want, "|") {
		t.Fatalf("long names: got %v want %v", got, want)
	}
}

func TestAssembleNamesSeparatePieces(t *testing.T) {
	got := assembleNames([]string{"鬼切", "大天狗", "玉藻前"}, testRoster)
	want := []string{"鬼切", "大天狗", "玉藻前"}
	if strings.Join(got, "|") != strings.Join(want, "|") {
		t.Fatalf("separate: got %v want %v", got, want)
	}
}

func TestAssembleNamesFixesOneCharTypo(t *testing.T) {
	// 「河童」被识成「河重」：同长度只差一字 → 纠成名录里的名字
	got := assembleNames([]string{"鲤鱼精金鱼姬海坊主河重"}, testRoster)
	want := []string{"鲤鱼精", "金鱼姬", "海坊主", "河童"}
	if strings.Join(got, "|") != strings.Join(want, "|") {
		t.Fatalf("typo: got %v want %v", got, want)
	}
}

func TestAssembleNamesUnknownKeepsText(t *testing.T) {
	// 名录里没有的名字：不要吞掉，原样返回，便于人工看日志
	got := assembleNames([]string{"原创式神"}, testRoster)
	if len(got) != 1 || got[0] != "原创式神" {
		t.Fatalf("unknown: got %v", got)
	}
}

func TestAssembleNamesEmpty(t *testing.T) {
	if got := assembleNames(nil, testRoster); len(got) != 0 {
		t.Fatalf("empty: got %v", got)
	}
	if got := assembleNames([]string{"  ", "·"}, testRoster); len(got) != 0 {
		t.Fatalf("blank: got %v", got)
	}
}

func TestCleanNameText(t *testing.T) {
	cases := map[string]string{
		" 鲤鱼精 ":      "鲤鱼精",
		"鲤鱼精,金鱼姬":    "鲤鱼精金鱼姬",
		"大天狗·高天铁羽":   "大天狗·高天铁羽",
		"「河童」":        "河童",
	}
	for in, want := range cases {
		if got := cleanNameText(in); got != want {
			t.Fatalf("clean(%q) = %q want %q", in, got, want)
		}
	}
}

func TestSegmentNamesPrefersFewerPieces(t *testing.T) {
	set := map[string]struct{}{"鬼切": {}, "大天狗": {}, "鬼王酒吞童子": {}}
	segs, ok := segmentNames("鬼王酒吞童子", set, 6)
	if !ok || len(segs) != 1 || segs[0] != "鬼王酒吞童子" {
		t.Fatalf("segment: %v %v", segs, ok)
	}
	// 无法完整切分时返回 false，交给兜底
	if _, ok := segmentNames("完全不认识的名字", set, 6); ok {
		t.Fatalf("segment should fail on unknown text")
	}
}

func TestTemplateFiles(t *testing.T) {
	// 三套命名约定都要覆盖到：老牌式神（觉醒前/后）、{名}.jpg + {名}觉醒.jpg、只有 {名}.jpg
	got := templateFiles("式神头像主256", "辉夜姬")
	want := []string{
		"式神头像主256/辉夜姬/辉夜姬觉醒前.jpg",
		"式神头像主256/辉夜姬/觉醒前.jpg",
		"式神头像主256/辉夜姬/辉夜姬觉醒后.jpg",
		"式神头像主256/辉夜姬/觉醒后.jpg",
		"式神头像主256/辉夜姬/辉夜姬.jpg",
		"式神头像主256/辉夜姬/辉夜姬觉醒.jpg",
		"式神头像主256/辉夜姬/辉夜姬.png",
		"式神头像主256/辉夜姬/辉夜姬_s.png",
	}
	if strings.Join(got, "|") != strings.Join(want, "|") {
		t.Fatalf("templateFiles: got %v want %v", got, want)
	}
	if len(got) != 8 {
		t.Fatalf("候选路径应为 6 条，实际 %d", len(got))
	}
}

func TestRemoveTarget(t *testing.T) {
	list := []pickTarget{{label: "葛叶"}, {label: "辉夜姬"}, {label: "酒吞童子"}}
	got := removeTarget(list, pickTarget{label: "辉夜姬"})
	if len(got) != 2 || got[0].label != "葛叶" || got[1].label != "酒吞童子" {
		t.Fatalf("removeTarget: got %v", targetLabels(got))
	}
	// 原切片被复用，但结果不能残留被删项
	if again := removeTarget(got, pickTarget{label: "不存在"}); len(again) != 2 {
		t.Fatalf("removeTarget on missing target changed list: %v", targetLabels(again))
	}
}

// targetsFromImages 应把每张图片本身当成唯一模板，label 用文件名（日志里能看出点了谁）。
func TestTargetsFromImages(t *testing.T) {
	// targetW=0 表示不缩放，这里只验证「一张图 = 一个目标、label 取文件名」
	got := targetsFromImages([]string{
		`D:\data\wiki_busts\busts\素材\招福达摩\03_招福达摩.png`,
		"/data/wiki_busts/busts/素材/奉为达摩/02_奉为达摩.png",
	}, 0)
	if len(got) != 2 {
		t.Fatalf("want 2 targets, got %d", len(got))
	}
	if got[0].label != "03_招福达摩.png" || got[1].label != "02_奉为达摩.png" {
		t.Fatalf("label 应取文件名，got %q / %q", got[0].label, got[1].label)
	}
	for i, w := range []string{
		`D:\data\wiki_busts\busts\素材\招福达摩\03_招福达摩.png`,
		"/data/wiki_busts/busts/素材/奉为达摩/02_奉为达摩.png",
	} {
		if len(got[i].templates) != 1 || got[i].templates[0] != w {
			t.Fatalf("target %d 模板应为原路径，got %v", i, got[i].templates)
		}
	}
}

// green_mask 默认开启（半身像是 RGBA 透明底），显式 false 时才关。
func TestWantGreenMask(t *testing.T) {
	if !(recommendParams{}).wantGreenMask() {
		t.Fatal("未配置时 green_mask 应默认开启")
	}
	off := false
	if (recommendParams{GreenMask: &off}).wantGreenMask() {
		t.Fatal("显式 false 时不应开启")
	}
	on := true
	if !(recommendParams{GreenMask: &on}).wantGreenMask() {
		t.Fatal("显式 true 时应开启")
	}
}
