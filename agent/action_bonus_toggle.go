package main

// BonusToggleAction：把加成开关设置成指定状态。
//
// 参数是 map[string]bool，键来自管线（自动御魂 / 组队副本 / 英杰试炼）：
//   drop_soul  御魂掉落加成（面板文案「八岐大蛇掉落额外的御魂材料」）
//   exp_100%   战斗胜利获得的经验增加100%
//   exp_50%    战斗胜利获得的经验增加50%
//   gold_100%  战斗胜利获得的金币增加100%
//   gold_50%   战斗胜利获得的金币增加50%
//
// 参考实现（references/MaaYYs-v3.13.6-MXU/agent/agent.exe）日志线索：
//   「开始设置 %d 个加成:」「未找到加成类型 %s 对应的文本」「设置 %s 加成失败」
//   「所有加成设置完成」「部分加成设置失败」「无效的加成类型: %s」
// 面板文案关键词直接取自它的字符串表。
//
// 状态判断：OCR 行定位后，在文字左侧（默认 26 ref px）取小块截图，按橙色范围
// （参考包 通用_关闭加成 的 ColorMatch 区间 [222,130,0]~[230,163,0] 放宽）判断是否已开启。
// 侧别/偏移/颜色范围/是否检查状态都是参数，待真机校准。
//
// 2026-12-18（A1-2）：离线实现 + 纯逻辑单测；实机验证需另行批准。

import (
	"encoding/json"
	"fmt"
	"image"
	"math"
	"sort"
	"strconv"
	"strings"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const bonusToggleName = "BonusToggleAction"

// bonusKeyOrder 固定顺序，保证同一份参数每次执行顺序一致、日志可对比。
var bonusKeyOrder = []string{"drop_soul", "exp_100%", "exp_50%", "gold_100%", "gold_50%"}

// bonusKeyLabels 每个键在加成面板上的 OCR 文案关键词（已去空格、全角转半角后匹配）。
var bonusKeyLabels = map[string][]string{
	"drop_soul": {"八岐大蛇掉落", "御魂材料", "御魂掉落加成"},
	"exp_100%":  {"经验增加100%"},
	"exp_50%":   {"经验增加50%"},
	"gold_100%": {"金币增加100%"},
	"gold_50%":  {"金币增加50%"},
}

type bonusTarget struct {
	Key     string
	Desired bool
}

type bonusToggleParams struct {
	Ref      []int `json:"ref"`
	PanelROI []int `json:"panel_roi"` // 加成列表面板

	CheckSide  string  `json:"check_side"`   // left（默认）| right：开关在文字哪一侧
	CheckDX    int     `json:"check_dx"`     // 开关中心离文字边缘的 ref 像素
	CheckDY    int     `json:"check_dy"`     // 纵向微调（ref 像素）
	CheckHalf  int     `json:"check_half"`   // 取色方块半宽（ref 像素）
	OnLower    []int   `json:"on_lower"`     // 开启态颜色下限（RGB）
	OnUpper    []int   `json:"on_upper"`     // 开启态颜色上限（RGB）
	OnMinRatio float64 `json:"on_min_ratio"` // 取色块中命中开启色的最小比例

	StateCheck *bool `json:"state_check"` // 默认 true；false = 不看状态直接点一次
	Verify     *bool `json:"verify"`      // 默认 true（仅 state_check=true 时生效）
	DryRun     bool  `json:"dry_run"`
	StepWaitMS int   `json:"step_wait_ms"`
}

func defaultBonusToggleParams() bonusToggleParams {
	v := true
	return bonusToggleParams{
		Ref:        []int{defaultActRefW, defaultActRefH},
		PanelROI:   []int{300, 90, 700, 430},
		CheckSide:  "left",
		CheckDX:    26,
		CheckDY:    0,
		CheckHalf:  6,
		OnLower:    []int{190, 100, 0},
		OnUpper:    []int{255, 205, 70},
		OnMinRatio: 0.10,
		StateCheck: &v,
		Verify:     &v,
		StepWaitMS: 250,
	}
}

func parseBonusToggleParams(raw string) (bonusToggleParams, error) {
	p := defaultBonusToggleParams()
	if strings.TrimSpace(raw) != "" {
		if err := json.Unmarshal([]byte(raw), &p); err != nil {
			return p, err
		}
	}
	def := defaultBonusToggleParams()
	if len(p.Ref) != 2 || p.Ref[0] <= 0 || p.Ref[1] <= 0 {
		p.Ref = def.Ref
	}
	if len(p.PanelROI) != 4 {
		p.PanelROI = def.PanelROI
	}
	if p.CheckSide == "" {
		p.CheckSide = def.CheckSide
	}
	if p.CheckSide != "left" && p.CheckSide != "right" {
		return p, fmt.Errorf("check_side 非法: %q（left|right）", p.CheckSide)
	}
	if p.CheckDX <= 0 {
		p.CheckDX = def.CheckDX
	}
	if p.CheckHalf <= 0 {
		p.CheckHalf = def.CheckHalf
	}
	if len(p.OnLower) != 3 {
		p.OnLower = def.OnLower
	}
	if len(p.OnUpper) != 3 {
		p.OnUpper = def.OnUpper
	}
	if p.OnMinRatio <= 0 || p.OnMinRatio > 1 {
		p.OnMinRatio = def.OnMinRatio
	}
	if p.StateCheck == nil {
		p.StateCheck = def.StateCheck
	}
	if p.Verify == nil {
		p.Verify = def.Verify
	}
	if p.StepWaitMS <= 0 {
		p.StepWaitMS = def.StepWaitMS
	}
	return p, nil
}

// parseBonusTargets 解析 {"drop_soul":true,...}；未知键报「无效的加成类型」。
// 值接受 bool、字符串 "true"/"false"/"1"/"0"/"是"/"否"、数字 0/1。
func parseBonusTargets(raw string) ([]bonusTarget, error) {
	if strings.TrimSpace(raw) == "" {
		return nil, fmt.Errorf("加成参数为空")
	}
	var m map[string]json.RawMessage
	if err := json.Unmarshal([]byte(raw), &m); err != nil {
		return nil, fmt.Errorf("解析参数失败: %v", err)
	}
	if len(m) == 0 {
		return nil, fmt.Errorf("加成参数为空")
	}
	known := make(map[string]bool, len(bonusKeyOrder))
	for _, k := range bonusKeyOrder {
		known[k] = true
	}
	var unknown []string
	for k := range m {
		if !known[k] {
			unknown = append(unknown, k)
		}
	}
	if len(unknown) > 0 {
		sort.Strings(unknown)
		return nil, fmt.Errorf("无效的加成类型: %s", strings.Join(unknown, ", "))
	}
	out := make([]bonusTarget, 0, len(m))
	for _, k := range bonusKeyOrder {
		rawVal, ok := m[k]
		if !ok {
			continue
		}
		b, err := parseLooseBool(rawVal)
		if err != nil {
			return nil, fmt.Errorf("加成 %s 的目标值非法: %v", k, err)
		}
		out = append(out, bonusTarget{Key: k, Desired: b})
	}
	return out, nil
}

func parseLooseBool(raw json.RawMessage) (bool, error) {
	s := strings.TrimSpace(string(raw))
	switch strings.ToLower(s) {
	case "true", "1", `"true"`, `"1"`, `"是"`, `"yes"`:
		return true, nil
	case "false", "0", `"false"`, `"0"`, `"否"`, `"no"`:
		return false, nil
	}
	if n, err := strconv.ParseFloat(s, 64); err == nil && (n == 0 || n == 1) {
		return n == 1, nil
	}
	if u, err := strconv.Unquote(s); err == nil {
		switch strings.ToLower(strings.TrimSpace(u)) {
		case "true", "1", "是", "yes":
			return true, nil
		case "false", "0", "否", "no":
			return false, nil
		}
	}
	return false, fmt.Errorf("无法解析为布尔值: %s", s)
}

// findBonusLine 在 OCR 结果中找某个加成键对应的面板文案行。
func findBonusLine(key string, lines []ocrItem) (ocrItem, bool) {
	kws := bonusKeyLabels[key]
	if len(kws) == 0 {
		return ocrItem{}, false
	}
	for _, l := range lines {
		t := normalizeOCRText(l.Text)
		for _, kw := range kws {
			if strings.Contains(t, normalizeOCRText(kw)) {
				return l, true
			}
		}
	}
	return ocrItem{}, false
}

// bonusBoxCenter 由 OCR 文字框推算开关的截图坐标。
func bonusBoxCenter(box maa.Rect, side string, dx, dy int, sx, sy float64) (int32, int32) {
	off := int(math.Round(float64(dx) * sx))
	var cx int
	if side == "right" {
		cx = box.X() + box.Width() + off
	} else {
		cx = box.X() - off
	}
	cy := box.Y() + box.Height()/2 + int(math.Round(float64(dy)*sy))
	return int32(cx), int32(cy)
}

// patchOnRatio 在以 (cx,cy) 为中心、半宽 half 的方块里统计命中 [lower,upper] 的像素比例。
func patchOnRatio(img *image.RGBA, cx, cy, half int, lower, upper [3]int) float64 {
	if img == nil || half <= 0 {
		return 0
	}
	b := img.Bounds()
	x0, x1 := cx-half, cx+half
	y0, y1 := cy-half, cy+half
	if x0 < b.Min.X {
		x0 = b.Min.X
	}
	if y0 < b.Min.Y {
		y0 = b.Min.Y
	}
	if x1 > b.Max.X-1 {
		x1 = b.Max.X - 1
	}
	if y1 > b.Max.Y-1 {
		y1 = b.Max.Y - 1
	}
	if x0 > x1 || y0 > y1 {
		return 0
	}
	total, hit := 0, 0
	for y := y0; y <= y1; y++ {
		for x := x0; x <= x1; x++ {
			r, g, bl, _ := img.At(x, y).RGBA()
			r8, g8, b8 := int(r>>8), int(g>>8), int(bl>>8)
			total++
			if r8 >= lower[0] && r8 <= upper[0] &&
				g8 >= lower[1] && g8 <= upper[1] &&
				b8 >= lower[2] && b8 <= upper[2] {
				hit++
			}
		}
	}
	if total == 0 {
		return 0
	}
	return float64(hit) / float64(total)
}

func rgb3(v []int) [3]int {
	out := [3]int{0, 0, 0}
	for i := 0; i < 3 && i < len(v); i++ {
		out[i] = v[i]
	}
	return out
}

// bonusState 返回某个 OCR 文案行对应开关当前是否开启。
func bonusState(scene *actScene, p bonusToggleParams, line ocrItem) bool {
	cx, cy := bonusBoxCenter(line.Box, p.CheckSide, p.CheckDX, p.CheckDY, scene.sx, scene.sy)
	half := p.CheckHalf
	if half < 1 {
		half = 1
	}
	// CheckHalf 是 ref 像素；换到截图像素空间（取较小方向的缩放）
	halfPx := int(math.Round(float64(half) * math.Min(scene.sx, scene.sy)))
	if halfPx < 1 {
		halfPx = 1
	}
	ratio := patchOnRatio(scene.img, int(cx), int(cy), halfPx, rgb3(p.OnLower), rgb3(p.OnUpper))
	return ratio >= p.OnMinRatio
}

// bonusCheckAll 对当前帧检查所有目标是否已处于期望状态（用于设置后复核）。
func bonusCheckAll(ctx *maa.Context, scene *actScene, p bonusToggleParams, targets []bonusTarget) bool {
	lines, ok := ocrScene(ctx, scene, p.PanelROI, 0.3)
	if !ok {
		logf("%s: 加成面板 OCR 失败", bonusToggleName)
		return false
	}
	all := true
	for _, t := range targets {
		line, found := findBonusLine(t.Key, lines)
		if !found {
			logf("%s: 未找到加成类型 %s 对应的文本", bonusToggleName, t.Key)
			all = false
			continue
		}
		on := bonusState(scene, p, line)
		if on != t.Desired {
			logf("%s: 设置 %s 加成失败", bonusToggleName, t.Key)
			all = false
		} else {
			logf("%s: %s 加成 = %v", bonusToggleName, t.Key, on)
		}
	}
	return all
}

// bonusApply 根据当前状态决定是否点击每个开关。
func bonusApply(ctx *maa.Context, scene *actScene, p bonusToggleParams, targets []bonusTarget) bool {
	lines, ok := ocrScene(ctx, scene, p.PanelROI, 0.3)
	if !ok {
		logf("%s: 加成面板 OCR 失败", bonusToggleName)
		return false
	}
	stateCheck := p.StateCheck != nil && *p.StateCheck
	all := true
	for _, t := range targets {
		line, found := findBonusLine(t.Key, lines)
		if !found {
			logf("%s: 未找到加成类型 %s 对应的文本", bonusToggleName, t.Key)
			all = false
			continue
		}
		cx, cy := bonusBoxCenter(line.Box, p.CheckSide, p.CheckDX, p.CheckDY, scene.sx, scene.sy)
		needClick := true
		if stateCheck {
			on := bonusState(scene, p, line)
			logf("%s: %s 当前=%v 目标=%v 开关@(%d,%d)", bonusToggleName, t.Key, on, t.Desired, cx, cy)
			if on == t.Desired {
				logf("%s: %s 已处于目标状态，跳过点击", bonusToggleName, t.Key)
				needClick = false
			}
		} else {
			logf("%s: %s 不做状态检查，直接点击开关@(%d,%d)", bonusToggleName, t.Key, cx, cy)
		}
		if !needClick || p.DryRun {
			continue
		}
		if !tap(ctx, cx, cy) {
			logf("%s: 点击 %s 加成开关失败", bonusToggleName, t.Key)
			all = false
			continue
		}
		sleepMS(p.StepWaitMS)
	}
	return all
}

// runBonusToggleAction 是 actBonusToggleAction 的真实实现。
func runBonusToggleAction(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	targets, err := parseBonusTargets(arg.CustomActionParam)
	if err != nil {
		logf("%s: %v", bonusToggleName, err)
		return false
	}
	p, err := parseBonusToggleParams(arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", bonusToggleName, err)
		return false
	}
	names := make([]string, 0, len(targets))
	for _, t := range targets {
		names = append(names, fmt.Sprintf("%s=%v", t.Key, t.Desired))
	}
	logf("%s: 开始设置 %d 个加成: %s（dry_run=%v）", bonusToggleName, len(targets), strings.Join(names, ", "), p.DryRun)

	scene, err := grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 截图失败: %v", bonusToggleName, err)
		return false
	}
	if !bonusApply(ctx, scene, p, targets) {
		logf("%s: 部分加成设置失败", bonusToggleName)
		return false
	}
	if p.DryRun {
		logf("%s: [dry_run] 不实际点击、不复核", bonusToggleName)
		return true
	}
	if p.Verify != nil && *p.Verify && p.StateCheck != nil && *p.StateCheck {
		scene2, err := grabActScene(ctx, p.Ref)
		if err != nil {
			logf("%s: 复核截图失败: %v", bonusToggleName, err)
			return false
		}
		if !bonusCheckAll(ctx, scene2, p, targets) {
			logf("%s: 部分加成设置失败", bonusToggleName)
			return false
		}
	}
	logf("%s: 所有加成设置完成", bonusToggleName)
	return true
}
