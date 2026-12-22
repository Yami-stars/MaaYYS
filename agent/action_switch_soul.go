package main

// SwitchSoul：按「分组 + 队伍」装载预设队伍（同时换式神与预设御魂）。
//
// 2026-12-21 实机采集（docs/实机采集-2026-12-21.md 一之三）：
//   - 入口在「式神录」主界面（pipeline 节点用 OCR expected 式神录 保证）。
//   - 点顶部「预设」→ 展开「队伍预设」面板：右侧是分组 tab，中间是该分组的队伍卡。
//   - 点分组名切换分组 → 出现该分组的队伍卡 → 点队伍名（选中）→
//     点队伍卡右上的「应用」圆钮（相对队伍名 OCR 中心偏移约 +386,+6 ref px）→
//     弹窗「即将更换式神…的预设御魂」+ 取消 / 确定 → 点「确定」即应用。
//   - 式神录左上返回箭头在 (30,27) 客户区（由 pipeline 的返回节点负责点，
//     本动作不管返回；调用后仍停留在预设面板/式神录，顶栏标题仍是「式神录」）。
//
// 坐标约定与 A1 同批动作一致（actions_ui.go）：参数用 1278×720 参考空间，
// 运行时由 actScene 映射到当前截图有效画面。界面没有稳定模板，
// 分组/队伍/确定全部用 OCR 文本定位，偏移量只用于「应用」圆钮。
//
// 注意：准备界面左下也有「预设」，但（用户 2026-12-21 明确）那里只能改式神、
// 不能改预设御魂，换阵容必须走本动作（式神录→预设）。

import (
	"encoding/json"
	"fmt"
	"math"
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const switchSoulName = "SwitchSoul"

type switchSoulParams struct {
	GroupName string `json:"group_name"`
	TeamName  string `json:"team_name"`

	Ref       []int `json:"ref"`
	PresetROI []int `json:"preset_roi"` // 顶部「预设」按钮所在区
	GroupROI  []int `json:"group_roi"`  // 右侧分组 tab 列表区
	TeamROI   []int `json:"team_roi"`   // 中间队伍卡列表区

	ApplyDX int `json:"apply_dx"` // 应用圆钮中心相对队伍名 OCR 中心的偏移（ref px）
	ApplyDY int `json:"apply_dy"`

	ConfirmText string `json:"confirm_text"` // 弹窗确认按钮文字（默认 确定）

	DryRun     bool  `json:"dry_run"`
	StepWaitMS int   `json:"step_wait_ms"`
	Verify     *bool `json:"verify"`
	Retries    int   `json:"retries"`
}

func defaultSwitchSoulParams() switchSoulParams {
	v := true
	return switchSoulParams{
		Ref:         []int{defaultActRefW, defaultActRefH},
		PresetROI:   []int{296, 64, 170, 64},
		GroupROI:    []int{1060, 80, 218, 460},
		TeamROI:     []int{470, 130, 610, 510},
		ApplyDX:     386,
		ApplyDY:     6,
		ConfirmText: "确定",
		StepWaitMS:  800,
		Verify:      &v,
		Retries:     2,
	}
}

func parseSwitchSoulParams(raw string) (switchSoulParams, error) {
	p := defaultSwitchSoulParams()
	if strings.TrimSpace(raw) != "" {
		if err := json.Unmarshal([]byte(raw), &p); err != nil {
			return p, err
		}
	}
	p.GroupName = strings.TrimSpace(p.GroupName)
	p.TeamName = strings.TrimSpace(p.TeamName)
	if p.GroupName == "" || p.TeamName == "" {
		return p, fmt.Errorf("group_name / team_name 不能为空")
	}
	def := defaultSwitchSoulParams()
	if len(p.Ref) != 2 || p.Ref[0] <= 0 || p.Ref[1] <= 0 {
		p.Ref = def.Ref
	}
	if len(p.PresetROI) != 4 {
		p.PresetROI = def.PresetROI
	}
	if len(p.GroupROI) != 4 {
		p.GroupROI = def.GroupROI
	}
	if len(p.TeamROI) != 4 {
		p.TeamROI = def.TeamROI
	}
	if strings.TrimSpace(p.ConfirmText) == "" {
		p.ConfirmText = def.ConfirmText
	}
	if p.StepWaitMS <= 0 {
		p.StepWaitMS = def.StepWaitMS
	}
	if p.Verify == nil {
		p.Verify = def.Verify
	}
	if p.Retries <= 0 {
		p.Retries = def.Retries
	}
	return p, nil
}

// pickOCRLine 在 OCR 行里找目标文本：优先去空白后完全相等，其次包含目标。
// 例如目标是「队伍1」时不应优先命中「队伍10」。
func pickOCRLine(lines []ocrItem, target string) (ocrItem, bool) {
	tgt := normalizeOCRText(strings.TrimSpace(target))
	if tgt == "" {
		return ocrItem{}, false
	}
	for _, l := range lines {
		if normalizeOCRText(l.Text) == tgt {
			return l, true
		}
	}
	for _, l := range lines {
		if strings.Contains(normalizeOCRText(l.Text), tgt) {
			return l, true
		}
	}
	return ocrItem{}, false
}

// applyButtonCenter 由队伍名 OCR 框计算「应用」圆钮的截图坐标。
func applyButtonCenter(line ocrItem, dx, dy int, sx, sy float64) (int32, int32) {
	cx := line.Box.X() + line.Box.Width()/2 + int(math.Round(float64(dx)*sx))
	cy := line.Box.Y() + line.Box.Height()/2 + int(math.Round(float64(dy)*sy))
	return int32(cx), int32(cy)
}

// switchSoulOpenPanel 在式神录界面点顶部「预设」打开队伍预设面板。
// 若面板已经打开（右侧分组区已经能看到目标分组），直接返回当前 scene。
func switchSoulOpenPanel(ctx *maa.Context, p switchSoulParams) (*actScene, bool) {
	scene, err := grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 截图失败: %v", switchSoulName, err)
		return nil, false
	}
	if lines, ok := ocrScene(ctx, scene, p.GroupROI, 0.3); ok {
		if _, found := pickOCRLine(lines, p.GroupName); found {
			logf("%s: 预设面板已打开（分组区看到 %q）", switchSoulName, p.GroupName)
			return scene, true
		}
	}
	lines, ok := ocrScene(ctx, scene, p.PresetROI, 0.3)
	if !ok {
		logf("%s: 预设按钮区 OCR 失败", switchSoulName)
		return nil, false
	}
	btn, found := pickOCRLine(lines, "预设")
	if !found {
		logf("%s: 未找到「预设」按钮（OCR: %s）", switchSoulName, joinOCRText(lines))
		return nil, false
	}
	bx := int32(btn.Box.X() + btn.Box.Width()/2)
	by := int32(btn.Box.Y() + btn.Box.Height()/2)
	if p.DryRun {
		logf("%s: [dry_run] 将点击「预设」@(%d,%d)", switchSoulName, bx, by)
		return scene, true
	}
	logf("%s: 点击「预设」@(%d,%d)", switchSoulName, bx, by)
	if !tap(ctx, bx, by) {
		logf("%s: 点击「预设」失败", switchSoulName)
		return nil, false
	}
	sleepMS(p.StepWaitMS)
	scene2, err := grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 面板截图失败: %v", switchSoulName, err)
		return nil, false
	}
	return scene2, true
}

// runSwitchSoul 是 actSwitchSoul 的真实实现。
func runSwitchSoul(ctx *maa.Context, arg *maa.CustomActionArg) bool {
	p, err := parseSwitchSoulParams(arg.CustomActionParam)
	if err != nil {
		logf("%s: 参数解析失败: %v", switchSoulName, err)
		return false
	}
	logf("%s: 开始切换预设: group=%q team=%q（dry_run=%v）", switchSoulName, p.GroupName, p.TeamName, p.DryRun)

	scene, ok := switchSoulOpenPanel(ctx, p)
	if !ok {
		return false
	}
	if p.DryRun {
		logf("%s: [dry_run] 停止，不实际切换", switchSoulName)
		return true
	}

	// 2) 选分组
	lines, ok := ocrScene(ctx, scene, p.GroupROI, 0.3)
	if !ok {
		logf("%s: 分组区 OCR 失败", switchSoulName)
		return false
	}
	grp, found := pickOCRLine(lines, p.GroupName)
	if !found {
		logf("%s: 未找到分组 %q（OCR: %s）", switchSoulName, p.GroupName, joinOCRText(lines))
		return false
	}
	gx := int32(grp.Box.X() + grp.Box.Width()/2)
	gy := int32(grp.Box.Y() + grp.Box.Height()/2)
	logf("%s: 点击分组 %q @(%d,%d)", switchSoulName, p.GroupName, gx, gy)
	if !tap(ctx, gx, gy) {
		logf("%s: 点击分组失败", switchSoulName)
		return false
	}
	sleepMS(p.StepWaitMS)

	// 3) 选队伍
	scene, err = grabActScene(ctx, p.Ref)
	if err != nil {
		logf("%s: 队伍区截图失败: %v", switchSoulName, err)
		return false
	}
	lines, ok = ocrScene(ctx, scene, p.TeamROI, 0.3)
	if !ok {
		logf("%s: 队伍区 OCR 失败", switchSoulName)
		return false
	}
	team, found := pickOCRLine(lines, p.TeamName)
	if !found {
		logf("%s: 未找到队伍 %q（OCR: %s）", switchSoulName, p.TeamName, joinOCRText(lines))
		return false
	}
	tx := int32(team.Box.X() + team.Box.Width()/2)
	ty := int32(team.Box.Y() + team.Box.Height()/2)
	logf("%s: 点击队伍 %q @(%d,%d)", switchSoulName, p.TeamName, tx, ty)
	if !tap(ctx, tx, ty) {
		logf("%s: 点击队伍失败", switchSoulName)
		return false
	}
	sleepMS(300)

	// 4) 点应用圆钮
	ax, ay := applyButtonCenter(team, p.ApplyDX, p.ApplyDY, scene.sx, scene.sy)
	logf("%s: 点击应用圆钮 @(%d,%d)", switchSoulName, ax, ay)
	if !tap(ctx, ax, ay) {
		logf("%s: 点击应用圆钮失败", switchSoulName)
		return false
	}
	sleepMS(p.StepWaitMS)

	// 5) 确认弹窗（两种表现都兼容，2026-12-22 实测）：
	//    a) 弹出「即将更换式神…的预设御魂」+ 取消/确定 → 点确定
	//    b) 不弹框，直接 toast「预设阵容更新成功 / 全队正在使用预设御魂和阴阳术」
	full := []int{0, 0, p.Ref[0], p.Ref[1]}
	confirmed := false
	clickedConfirm := false
	var dlgLines []ocrItem
	deadline := time.Now().Add(3500 * time.Millisecond)
	for time.Now().Before(deadline) {
		scene, err = grabActScene(ctx, p.Ref)
		if err != nil {
			sleepMS(300)
			continue
		}
		lines2, ok := ocrScene(ctx, scene, full, 0.3)
		if !ok {
			sleepMS(300)
			continue
		}
		dlgLines = lines2
		dlgText := normalizeOCRText(joinOCRText(dlgLines))
		if confirm, found := pickOCRLine(dlgLines, p.ConfirmText); found {
			cx := int32(confirm.Box.X() + confirm.Box.Width()/2)
			cy := int32(confirm.Box.Y() + confirm.Box.Height()/2)
			logf("%s: 点击确认 @(%d,%d)", switchSoulName, cx, cy)
			if !tap(ctx, cx, cy) {
				logf("%s: 点击确认失败", switchSoulName)
				return false
			}
			clickedConfirm = true
			confirmed = true
			sleepMS(p.StepWaitMS)
			break
		}
		if strings.Contains(dlgText, "更新成功") || strings.Contains(dlgText, "正在使用预设御魂") {
			logf("%s: 已直接应用成功（无确认弹窗，出现更新成功提示）", switchSoulName)
			confirmed = true
			break
		}
		sleepMS(400)
	}
	if !confirmed {
		logf("%s: 点击应用后未见确认弹窗或成功提示（OCR: %s），按已应用继续", switchSoulName, clipText(joinOCRText(dlgLines), 80))
	}
	if clickedConfirm {
		// 复核：确认弹窗已消失
		scene, err = grabActScene(ctx, p.Ref)
		if err == nil {
			if after, ok := ocrScene(ctx, scene, full, 0.3); ok {
				if _, still := pickOCRLine(after, p.ConfirmText); still {
					logf("%s: 点击确认后弹窗仍在，切换可能未生效", switchSoulName)
					return false
				}
			}
		}
	}
	logf("%s: 预设切换完成: group=%q team=%q", switchSoulName, p.GroupName, p.TeamName)
	return true
}
