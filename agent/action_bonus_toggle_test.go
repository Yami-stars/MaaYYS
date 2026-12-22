package main

import (
	"image"
	"image/color"
	"strings"
	"testing"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

func TestParseBonusTargets(t *testing.T) {
	// 管线真实参数：自动御魂-关闭加成
	targets, err := parseBonusTargets(`{"drop_soul": false}`)
	if err != nil {
		t.Fatalf("解析失败: %v", err)
	}
	if len(targets) != 1 || targets[0].Key != "drop_soul" || targets[0].Desired {
		t.Fatalf("结果不对: %+v", targets)
	}

	// 多键顺序固定为 bonusKeyOrder，且兼容字符串/中文布尔
	targets, err = parseBonusTargets(`{"gold_50%": "true", "exp_100%": "是", "exp_50%": 0, "gold_100%": false}`)
	if err != nil {
		t.Fatalf("解析失败: %v", err)
	}
	wantOrder := []string{"exp_100%", "exp_50%", "gold_100%", "gold_50%"}
	if len(targets) != len(wantOrder) {
		t.Fatalf("数量不对: %+v", targets)
	}
	for i, k := range wantOrder {
		if targets[i].Key != k {
			t.Fatalf("顺序不对: %+v", targets)
		}
	}
	if !targets[0].Desired || targets[1].Desired || targets[2].Desired || !targets[3].Desired {
		t.Fatalf("布尔解析不对: %+v", targets)
	}

	// 未知键
	_, err = parseBonusTargets(`{"drop_soul": true, "drop_awake": true}`)
	if err == nil || !strings.Contains(err.Error(), "无效的加成类型") || !strings.Contains(err.Error(), "drop_awake") {
		t.Fatalf("未知键应报无效的加成类型: %v", err)
	}
	// 非法值/空参数
	for _, raw := range []string{``, `{}`, `{"drop_soul": "maybe"}`} {
		if _, err := parseBonusTargets(raw); err == nil {
			t.Fatalf("%q 应报错", raw)
		}
	}
}

func TestFindBonusLine(t *testing.T) {
	lines := []ocrItem{
		{Text: "战斗 胜利 获得的经验增加５０％", Box: maa.Rect{100, 40, 200, 22}},
		{Text: "战斗胜利获得的金币增加100%", Box: maa.Rect{100, 80, 200, 22}},
		{Text: "八岐大蛇掉落额外的御魂材料", Box: maa.Rect{100, 120, 220, 22}},
	}
	exp50, ok := findBonusLine("exp_50%", lines)
	if !ok || exp50.Box.Y() != 40 {
		t.Fatalf("exp_50%% 未命中: %+v %v", exp50, ok)
	}
	gold100, ok := findBonusLine("gold_100%", lines)
	if !ok || gold100.Box.Y() != 80 {
		t.Fatalf("gold_100%% 未命中: %+v %v", gold100, ok)
	}
	drop, ok := findBonusLine("drop_soul", lines)
	if !ok || drop.Box.Y() != 120 {
		t.Fatalf("drop_soul 未命中: %+v %v", drop, ok)
	}
	if _, ok := findBonusLine("exp_100%", lines); ok {
		t.Fatal("经验100% 不应命中")
	}
	if _, ok := findBonusLine("unknown", lines); ok {
		t.Fatal("未知键不应命中")
	}
}

func TestParseBonusToggleParams(t *testing.T) {
	p, err := parseBonusToggleParams(`{"drop_soul": true}`)
	if err != nil {
		t.Fatalf("解析失败: %v", err)
	}
	if p.CheckSide != "left" || p.CheckDX != 26 || p.CheckHalf != 6 {
		t.Fatalf("默认几何不对: %+v", p)
	}
	if len(p.OnLower) != 3 || len(p.OnUpper) != 3 || p.OnMinRatio <= 0 {
		t.Fatalf("默认颜色参数不对: %+v", p)
	}
	if p.StateCheck == nil || !*p.StateCheck || p.Verify == nil || !*p.Verify {
		t.Fatal("state_check/verify 默认应为 true")
	}
	if _, err := parseBonusToggleParams(`{"drop_soul": true, "check_side": "up"}`); err == nil {
		t.Fatal("非法 check_side 应报错")
	}
	// 覆盖部分参数
	p2, err := parseBonusToggleParams(`{"check_side":"right","check_dx":40,"check_half":4,"state_check":false}`)
	if err != nil {
		t.Fatalf("解析失败: %v", err)
	}
	if p2.CheckSide != "right" || p2.CheckDX != 40 || p2.CheckHalf != 4 || *p2.StateCheck {
		t.Fatalf("覆盖未生效: %+v", p2)
	}
}

func TestBonusBoxCenter(t *testing.T) {
	box := maa.Rect{100, 50, 200, 20}
	cx, cy := bonusBoxCenter(box, "left", 26, 0, 1, 1)
	if cx != 74 || cy != 60 {
		t.Fatalf("left: got (%d,%d), want (74,60)", cx, cy)
	}
	cx, cy = bonusBoxCenter(box, "right", 26, 2, 1, 1)
	if cx != 326 || cy != 62 {
		t.Fatalf("right: got (%d,%d), want (326,62)", cx, cy)
	}
	// 缩放 0.5 时偏移也减半
	cx, _ = bonusBoxCenter(box, "left", 26, 0, 0.5, 0.5)
	if cx != 87 {
		t.Fatalf("缩放后 left: got %d, want 87", cx)
	}
}

func TestPatchOnRatio(t *testing.T) {
	img := image.NewRGBA(image.Rect(0, 0, 40, 40))
	// 左半边涂成开启橙，右半边灰
	for y := 0; y < 40; y++ {
		for x := 0; x < 40; x++ {
			if x < 20 {
				img.SetRGBA(x, y, color.RGBA{225, 150, 20, 255})
			} else {
				img.SetRGBA(x, y, color.RGBA{90, 90, 90, 255})
			}
		}
	}
	on := [3]int{190, 100, 0}
	up := [3]int{255, 205, 70}
	// 完全落在橙色区
	if r := patchOnRatio(img, 8, 20, 4, on, up); r < 0.99 {
		t.Fatalf("橙色区命中率应≈1，got %.2f", r)
	}
	// 完全落在灰色区
	if r := patchOnRatio(img, 32, 20, 4, on, up); r > 0.01 {
		t.Fatalf("灰色区命中率应≈0，got %.2f", r)
	}
	// 跨边界：一半一半
	r := patchOnRatio(img, 20, 20, 4, on, up)
	if r < 0.35 || r > 0.65 {
		t.Fatalf("跨界命中率应≈0.5，got %.2f", r)
	}
	// 越界不 panic
	if r := patchOnRatio(img, -100, -100, 4, on, up); r != 0 {
		t.Fatalf("越界应返回 0，got %.2f", r)
	}
}
