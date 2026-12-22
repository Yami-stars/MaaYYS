// ShopPurchaseGate：商店购买周期门。
//
// 用于「每周购物」任务：杂货铺 / 秘卷屋 / 功勋商店默认每周只买一次（周一起算），
// 也可切换为每日一次。本周期已经执行过则返回 false，由管线 on_error 跳过整个任务。
//
// 状态文件默认写在 agent 工作目录的上一级 config/ 下（即 App BaseDirectory/config/
// shop_purchase_state.json，与 maayys.json 同目录），可用 state_path 参数覆盖。
package main

import (
	"encoding/json"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"

	maa "github.com/MaaXYZ/maa-framework-go/v4"
)

const (
	defaultShopGateStatePath = "../config/shop_purchase_state.json"
	shopGatePeriodWeekly     = "weekly"
	shopGatePeriodDaily      = "daily"
	shopGateDefaultKey       = "shops"
)

// shopGateState 按周期分表保存「key -> 周期标识」。
// weekly 用 ISO 周（yyyy-Www，周一起算），daily 用 yyyy-MM-dd。
type shopGateState struct {
	Weekly map[string]string `json:"weekly"`
	Daily  map[string]string `json:"daily"`
}

// shopGateNow 便于测试注入时间。
var shopGateNow = time.Now

// shopGatePeriodToken 返回规范化后的周期名与本周期标识。
func shopGatePeriodToken(period string, now time.Time) (string, string, error) {
	switch strings.ToLower(strings.TrimSpace(period)) {
	case "", shopGatePeriodWeekly, "每周", "每周一次":
		y, w := now.ISOWeek()
		return shopGatePeriodWeekly, fmt.Sprintf("%04d-W%02d", y, w), nil
	case shopGatePeriodDaily, "每日", "每日一次", "每天":
		return shopGatePeriodDaily, now.Format("2006-01-02"), nil
	default:
		return "", "", fmt.Errorf("无效的周期 %q（只支持 weekly / daily）", period)
	}
}

// evaluateShopGate 纯函数：判断本周期是否放行，并返回更新后的状态与周期标识。
func evaluateShopGate(state shopGateState, key, period string, now time.Time) (bool, shopGateState, string, error) {
	key = strings.TrimSpace(key)
	if key == "" {
		key = shopGateDefaultKey
	}
	p, token, err := shopGatePeriodToken(period, now)
	if err != nil {
		return false, state, "", err
	}
	if state.Weekly == nil {
		state.Weekly = map[string]string{}
	}
	if state.Daily == nil {
		state.Daily = map[string]string{}
	}
	table := state.Weekly
	if p == shopGatePeriodDaily {
		table = state.Daily
	}
	if table[key] == token {
		return false, state, token, nil
	}
	table[key] = token
	return true, state, token, nil
}

// loadShopGateState 读状态文件；文件不存在或损坏时按空白状态处理（不阻止任务）。
func loadShopGateState(path string) shopGateState {
	raw, err := os.ReadFile(path)
	if err != nil {
		return shopGateState{}
	}
	var st shopGateState
	if err := json.Unmarshal(raw, &st); err != nil {
		logf("ShopPurchaseGate: 状态文件损坏，按空白状态处理: %s (%v)", path, err)
		return shopGateState{}
	}
	return st
}

// saveShopGateState 先写临时文件再改名，避免中断留下半个 JSON。
func saveShopGateState(path string, st shopGateState) error {
	if dir := filepath.Dir(path); dir != "" && dir != "." {
		if err := os.MkdirAll(dir, 0o755); err != nil {
			return err
		}
	}
	raw, err := json.MarshalIndent(st, "", "  ")
	if err != nil {
		return err
	}
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, raw, 0o644); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

// actShopPurchaseGate {key?, period?, state_path?}
// 本周期未执行过 → 记录并返回 true；已执行过 → 返回 false（走 on_error 跳过）。
func actShopPurchaseGate(_ *maa.Context, arg *maa.CustomActionArg) bool {
	var p struct {
		Key       string `json:"key"`
		Period    string `json:"period"`
		StatePath string `json:"state_path"`
	}
	if err := json.Unmarshal([]byte(arg.CustomActionParam), &p); err != nil {
		return paramErr("ShopPurchaseGate", err)
	}
	path := strings.TrimSpace(p.StatePath)
	if path == "" {
		path = defaultShopGateStatePath
	}
	now := shopGateNow()
	allow, updated, token, err := evaluateShopGate(loadShopGateState(path), p.Key, p.Period, now)
	if err != nil {
		return paramErr("ShopPurchaseGate", err)
	}
	if !allow {
		logf("ShopPurchaseGate: key=%q period=%s token=%s 本周期已执行，跳过", p.Key, p.Period, token)
		return false
	}
	if saveErr := saveShopGateState(path, updated); saveErr != nil {
		// 状态写不进去也不阻止本次购买，免得用户当天啥也没买到。
		logf("ShopPurchaseGate: 写状态文件失败 %s: %v（本次仍放行）", path, saveErr)
	} else {
		logf("ShopPurchaseGate: key=%q period=%s token=%s 放行并记录", p.Key, p.Period, token)
	}
	return true
}
