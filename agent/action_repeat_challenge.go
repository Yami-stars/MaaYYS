package main

// RepeatChallengeNTimes：设置「自动挑战次数」弹窗。
//
// 管线里有两类用法：
//   - 设置次数：expected_number=N, start_repeat=true  → 填次数 + 点开关开启自动重复；
//   - 关闭自动次数：expected_number=1, start_repeat=false → 只把次数填成 1，不点开关。
//
// 参考实现（references/MaaYYs-v3.13.6-MXU/agent/agent.exe）的日志线索：
//   - 「当前设置次数为%s」「当前数字与期望数字相同,完成次数设置」
//   - 「开始点击自动允许次数设置」「开始点击数字」「点击数字完成」
// 参考包 通用.json 里的 通用_识别挑战次数 / 设置挑战次数_* 节点给出了这套弹窗的
// 默认几何位置（下方默认值取自它们，1278×720 参考空间）。
//
// 2026-12-18（A1-1）：离线实现 + 参数/纯逻辑单测；坐标与颜色待真机校准，
// 实机验证需另行批准。

import (
	"encoding/json"
	"fmt"
	"regexp"
	"strconv"
	"strings"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const repeatChallengeName = "RepeatChallengeNTimes"

var reDigitsRun = regexp.MustCompile(`\d+`)

type repeatChallengeParams struct {
	ExpectedNumber int   `json:"expected_number"`
	CountTarget    int   `json:"count_target"` // 别名（TaskCounter 风格）
	Target         int   `json:"target"`       // 别名
	StartRepeat    bool  `json:"start_repeat"`
	IsRepeat       *bool `json:"is_repeat"` // 别名

	Ref        []int  `json:"ref"`
	CountROI   []int  `json:"count_roi"`    // 当前次数显示区（OCR 读数字）
	EditROI    []int  `json:"edit_roi"`     // 点它打开数字键盘
	KeypadROI  []int  `json:"keypad_roi"`   // 数字键盘区（OCR 找数字键）
	ConfirmROI []int  `json:"confirm_roi"`  // 确定按钮区
	ConfirmTxt string `json:"confirm_text"` // 默认 "确定|确认"
	SwitchROI  []int  `json:"switch_roi"`   // 自动挑战开关区

	// SwitchToggle：on_start（默认，仅 start_repeat=true 时点一次开关）/ always / never。
	SwitchToggle string `json:"switch_toggle"`
	Verify       *bool  `json:"verify"`
	DryRun       bool   `json:"dry_run"`
	StepWaitMS   int    `json:"step_wait_ms"`
	DigitGapMS   int    `json:"digit_gap_ms"`
}

func defaultRepeatChallengeParams() repeatChallengeParams {
	v := true
	return repeatChallengeParams{
		Ref:          []int{defaultActRefW, defaultActRefH},
		CountROI:     []int{309, 478, 78, 35},
		EditROI:      []int{324, 484, 38, 21},
		KeypadROI:    []int{324, 527, 307, 178},
		ConfirmROI:   []int{563, 650, 64, 49},
		ConfirmTxt:   "确定|确认",
		SwitchROI:    []int{252, 444, 43, 43},
		SwitchToggle: "on_start",
		Verify:       &v,
		StepWaitMS:   700,
		DigitGapMS:   150,
	}
}

func parseRepeatChallengeParams(raw string) (repeatChallengeParams, error) {
	p := defaultRepeatChallengeParams()
	if strings.TrimSpace(raw) != "" {
		if err := json.Unmarshal([]byte(raw), &p); err != nil {
			return p, err
		}
	}
	if p.ExpectedNumber == 0 {
		switch {
		case p.CountTarget > 0:
			p.ExpectedNumber = p.CountTarget
		case p.Target > 0:
			p.ExpectedNumber = p.Target
		}
	}
	if p.IsRepeat != nil {
		p.StartRepeat = *p.IsRepeat
	}
	if p.ExpectedNumber <= 0 {
		return p, fmt.Errorf("expected_number 必须为正整数")
	}
	def := defaultRepeatChallengeParams()
	if len(p.Ref) != 2 || p.Ref[0] <= 0 || p.Ref[1] <= 0 {
		p.Ref = def.Ref
	}
	if len(p.CountROI) != 4 {
		p.CountROI = def.CountROI
	}
	if len(p.EditROI) != 4 {
		p.EditROI = def.EditROI
	}
	if len(p.KeypadROI) != 4 {
		p.KeypadROI = def.KeypadROI
	}
	if len(p.ConfirmROI) != 4 {
		p.ConfirmROI = def.ConfirmROI
	}
	if len(p.SwitchROI) != 4 {
		p.SwitchROI = def.SwitchROI
	}
	if strings.TrimSpace(p.ConfirmTxt) == "" {
		p.ConfirmTxt = def.ConfirmTxt
	}
	switch p.SwitchToggle {
	case "", "on_start":
		p.SwitchToggle = "on_start"
	case "always", "never":
	default:
		return p, fmt.Errorf("switch_toggle 非法: %q（on_start|always|never）", p.SwitchToggle)
	}
	if p.Verify == nil {
		p.Verify = def.Verify
	}
	if p.StepWaitMS <= 0 {
		p.StepWaitMS = def.StepWaitMS
	}
	if p.DigitGapMS <= 0 {
		p.DigitGapMS = def.DigitGapMS
	}
	return p, nil
}

// extractFirstNumber 从 OCR 文本里取第一个连续数字（全角数字先归一化）。
func extractFirstNumber(text string) (int, bool) {
	norm := normalizeOCRText(text)
	m := reDigitsRun.FindString(norm)
	if m == "" {
		return 0, false
	}
	n, err := strconv.Atoi(m)
	if err != nil {
		return 0, false
	}
	return n, true
}

// planDigitTaps 按 target 的十进制数字顺序，从 OCR 结果里挑出对应数字键。
// 数字键必须是「只含一个数字」的独立 OCR 框；读成一串（如 "1234567890"）则失败。
func planDigitTaps(target int, lines []ocrItem) ([]ocrItem, error) {
	if target <= 0 {
		return nil, fmt.Errorf("目标次数必须为正整数")
	}
	keys := make(map[string]ocrItem, 10)
	for _, l := range lines {
		t := strings.TrimSpace(normalizeOCRText(l.Text))
		r := []rune(t)
		if len(r) != 1 || r[0] < '0' || r[0] > '9' {
			continue
		}
		if _, exists := keys[string(r[0])]; !exists {
			keys[string(r[0])] = l
		}
	}
	digits := strconv.Itoa(target)
	out := make([]ocrItem, 0, len(digits))
	for _, ch := range digits {
		it, ok := keys[string(ch)]
		if !ok {
			return nil, fmt.Errorf("数字键盘上找不到数字 %q", string(ch))
		}
		out = append(out, it)
	}
	return out, nil
}

// findConfirmLine 在 OCR 行里找匹配 pattern（以 | 分隔多个关键词）的那一行。
func findConfirmLine(lines []ocrItem, pattern string) (ocrItem, bool) {
	parts := strings.Split(pattern, "|")
	for _, l := range lines {
		t := normalizeOCRText(l.Text)
		for _, part := range parts {
			pt := normalizeOCRText(part)
			if pt != "" && strings.Contains(t, pt) {
				return l, true
			}
		}
	}
	return ocrItem{}, false
}

func shouldClickSwitch(mode string, startRepeat bool) bool {
	switch mode {
	case "always":
		return true
	case "never":
		return false
	default:
		return startRepeat
	}
}

// repeatReadCount 截新帧，在 count_roi 里 OCR 当前次数。
func repeatReadCount(ctx *maa.Context, p repeatChallengeParams) (int, bool) {
	scene, err := grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 截图失败: %v", repeatChallengeName, err)
		return 0, false
	}
	lines, ok := ocrScene(ctx, scene, p.CountROI, 0.3)
	if !ok {
		return 0, false
	}
	return extractFirstNumber(joinOCRText(lines))
}

// repeatSetCount 执行「点次数 → 点数字键 → 点确定 → 复核」。
func repeatSetCount(ctx *maa.Context, p repeatChallengeParams) bool {
	scene, err := grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 截图失败: %v", repeatChallengeName, err)
		return false
	}
	ex, ey := scene.center(p.EditROI)
	if p.DryRun {
		logf("%s: [dry_run] 将点击次数编辑区 (%d,%d)，输入 %d", repeatChallengeName, ex, ey, p.ExpectedNumber)
		return true
	}
	logf("%s: 点击次数编辑区 @(%d,%d)", repeatChallengeName, ex, ey)
	if !tap(ctx, ex, ey) {
		logf("%s: 点击次数编辑区失败", repeatChallengeName)
		return false
	}
	sleepMS(p.StepWaitMS)

	scene, err = grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 数字键盘截图失败: %v", repeatChallengeName, err)
		return false
	}
	lines, ok := ocrScene(ctx, scene, p.KeypadROI, 0.3)
	if !ok {
		logf("%s: 数字键盘 OCR 失败", repeatChallengeName)
		return false
	}
	taps, err := planDigitTaps(p.ExpectedNumber, lines)
	if err != nil {
		logf("%s: 无法输入次数 %d: %v（键盘 OCR: %s）", repeatChallengeName, p.ExpectedNumber, err, joinOCRText(lines))
		return false
	}
	for i, key := range taps {
		kx := int32(key.Box.X() + key.Box.Width()/2)
		ky := int32(key.Box.Y() + key.Box.Height()/2)
		logf("%s: 点击数字 %q @(%d,%d)", repeatChallengeName, strings.TrimSpace(key.Text), kx, ky)
		if !tap(ctx, kx, ky) {
			logf("%s: 点击数字键失败", repeatChallengeName)
			return false
		}
		if i < len(taps)-1 {
			sleepMS(p.DigitGapMS)
		}
	}
	sleepMS(200)

	scene, err = grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 确定按钮截图失败: %v", repeatChallengeName, err)
		return false
	}
	confirmLines, ok := ocrScene(ctx, scene, p.ConfirmROI, 0.3)
	if !ok {
		logf("%s: 确定按钮 OCR 失败", repeatChallengeName)
		return false
	}
	confirm, found := findConfirmLine(confirmLines, p.ConfirmTxt)
	if !found {
		logf("%s: 未找到确定按钮（OCR: %s）", repeatChallengeName, joinOCRText(confirmLines))
		return false
	}
	cx := int32(confirm.Box.X() + confirm.Box.Width()/2)
	cy := int32(confirm.Box.Y() + confirm.Box.Height()/2)
	logf("%s: 点击确定 @(%d,%d)", repeatChallengeName, cx, cy)
	if !tap(ctx, cx, cy) {
		logf("%s: 点击确定失败", repeatChallengeName)
		return false
	}
	sleepMS(p.StepWaitMS)

	if p.Verify != nil && *p.Verify {
		if got, ok := repeatReadCount(ctx, p); ok && got != p.ExpectedNumber {
			logf("%s: 设置后复核次数为 %d，与期望 %d 不一致", repeatChallengeName, got, p.ExpectedNumber)
			return false
		}
	}
	return true
}

// runRepeatChallengeNTimes 是 actRepeatChallengeNTimes 的真实实现。
func runRepeatChallengeNTimes(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	p, err := parseRepeatChallengeParams(arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", repeatChallengeName, err)
		return false
	}
	logf("%s: 开始设置自动挑战次数: expected_number=%d start_repeat=%v switch_toggle=%s",
		repeatChallengeName, p.ExpectedNumber, p.StartRepeat, p.SwitchToggle)

	cur, got := repeatReadCount(ctx, p)
	if got {
		logf("%s: 当前设置次数为%d", repeatChallengeName, cur)
	}
	if got && cur == p.ExpectedNumber {
		logf("%s: 当前数字与期望数字相同,完成次数设置", repeatChallengeName)
	} else {
		if !repeatSetCount(ctx, p) {
			return false
		}
	}

	if shouldClickSwitch(p.SwitchToggle, p.StartRepeat) {
		if p.DryRun {
			logf("%s: [dry_run] 将点击自动次数开关", repeatChallengeName)
		} else {
			scene, err := grabActScene(ctx, p.Ref)
			if err != nil {
				logf("%s: 截图失败: %v", repeatChallengeName, err)
				return false
			}
			sx, sy := scene.center(p.SwitchROI)
			logf("%s: 点击自动次数开关 @(%d,%d)", repeatChallengeName, sx, sy)
			if !tap(ctx, sx, sy) {
				logf("%s: 点击自动次数开关失败", repeatChallengeName)
				return false
			}
			sleepMS(p.StepWaitMS)
		}
	}
	return true
}
