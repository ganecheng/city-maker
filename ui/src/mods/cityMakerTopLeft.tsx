import React, { useMemo, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import styles from "./cityMakerTopLeft.module.scss";

const PANEL_STATE = bindValue<string>(
  "CityMaker",
  "panelState",
  JSON.stringify({
    state: "idle",
    message: "空闲",
    processed: 0,
    total: 0,
    built: 0,
    failed: 0,
    ledger: 0,
  }),
);

interface FailureItem {
  prefab: string;
  group: string;
  x1: number;
  z1: number;
  x2: number;
  z2: number;
  error: string;
}

interface PlanInfo {
  groundPieces: number;
  tunnelPieces: number;
  surface: number;
  tunnelConflictBreak: number;
  blockedObstacle: number;
  blockedObstacleNearby: number;
  blockedBuilding: number;
  blockedExistingRoad: number;
  blockedWaterBank: number;
  blockedRiver: number;
  bigWater: number;
  steep: number;
  tunnelPlanTotal: number;
  tunnelPlanFailures: number;
  tunnelFailuresByBlocker: Record<string, number>;
}

interface PanelState {
  state: string;
  stage: string;
  message: string;
  processed: number;
  total: number;
  built: number;
  failed: number;
  ledger: number;
  plan: PlanInfo;
  failures: FailureItem[];
}

const STATE_LABELS: Record<string, string> = {
  idle: "空闲",
  planning: "规划中",
  running: "建设中",
  stopping: "正在停止",
  done: "已完成",
  cancelled: "已停止",
  failed: "失败",
};

const STAGE_LABELS: Record<string, string> = {
  idle: "空闲",
  planning: "规划中",
  batch: "批量提交中",
  fallback: "原生回退中",
  build: "建设中",
  stopping: "正在停止",
  done: "已完成",
  cancelled: "已停止",
  failed: "失败",
};

const EMPTY_PLAN: PlanInfo = {
  groundPieces: 0,
  tunnelPieces: 0,
  surface: 0,
  tunnelConflictBreak: 0,
  blockedObstacle: 0,
  blockedObstacleNearby: 0,
  blockedBuilding: 0,
  blockedExistingRoad: 0,
  blockedWaterBank: 0,
  blockedRiver: 0,
  bigWater: 0,
  steep: 0,
  tunnelPlanTotal: 0,
  tunnelPlanFailures: 0,
  tunnelFailuresByBlocker: {},
};

const EMPTY_STATE: PanelState = {
  state: "idle",
  stage: "idle",
  message: "",
  processed: 0,
  total: 0,
  built: 0,
  failed: 0,
  ledger: 0,
  plan: EMPTY_PLAN,
  failures: [],
};

export const CityMakerTopLeft = () => {
  const [open, setOpen] = useState(false);
  const raw = useValue(PANEL_STATE);

  const state = useMemo<PanelState>(() => {
    try {
      const parsed = JSON.parse(raw);
      const failures: FailureItem[] = Array.isArray(parsed.failures)
        ? parsed.failures.map((item: any) => ({
            prefab: String(item.prefab ?? ""),
            group: String(item.group ?? ""),
            x1: Number(item.x1 ?? 0),
            z1: Number(item.z1 ?? 0),
            x2: Number(item.x2 ?? 0),
            z2: Number(item.z2 ?? 0),
            error: String(item.error ?? ""),
          }))
        : [];
      const rawPlan = parsed.plan ?? {};
      const blockerCounts: Record<string, number> = {};
      if (rawPlan.tunnelFailuresByBlocker && typeof rawPlan.tunnelFailuresByBlocker === "object") {
        for (const [key, value] of Object.entries(rawPlan.tunnelFailuresByBlocker)) {
          blockerCounts[key] = Number(value ?? 0);
        }
      }
      const plan: PlanInfo = {
        groundPieces: Number(rawPlan.groundPieces ?? 0),
        tunnelPieces: Number(rawPlan.tunnelPieces ?? 0),
        surface: Number(rawPlan.surface ?? 0),
        tunnelConflictBreak: Number(rawPlan.tunnelConflictBreak ?? 0),
        blockedObstacle: Number(rawPlan.blockedObstacle ?? 0),
        blockedObstacleNearby: Number(rawPlan.blockedObstacleNearby ?? 0),
        blockedBuilding: Number(rawPlan.blockedBuilding ?? 0),
        blockedExistingRoad: Number(rawPlan.blockedExistingRoad ?? 0),
        blockedWaterBank: Number(rawPlan.blockedWaterBank ?? 0),
        blockedRiver: Number(rawPlan.blockedRiver ?? 0),
        bigWater: Number(rawPlan.bigWater ?? 0),
        steep: Number(rawPlan.steep ?? 0),
        tunnelPlanTotal: Number(rawPlan.tunnelPlanTotal ?? 0),
        tunnelPlanFailures: Number(rawPlan.tunnelPlanFailures ?? 0),
        tunnelFailuresByBlocker: blockerCounts,
      };
      return {
        state: String(parsed.state ?? "idle"),
        stage: String(parsed.stage ?? parsed.state ?? "idle"),
        message: String(parsed.message ?? ""),
        processed: Number(parsed.processed ?? 0),
        total: Number(parsed.total ?? 0),
        built: Number(parsed.built ?? 0),
        failed: Number(parsed.failed ?? 0),
        ledger: Number(parsed.ledger ?? 0),
        plan,
        failures,
      };
    } catch {
      return EMPTY_STATE;
    }
  }, [raw]);

  const busy =
    state.state === "planning" ||
    state.state === "running" ||
    state.state === "stopping";
  const percent = state.total > 0 ? Math.min(100, Math.round((state.processed / state.total) * 100)) : 0;
  const label = STAGE_LABELS[state.stage] ?? STATE_LABELS[state.state] ?? state.state;
  const plan = state.plan;
  const blockedObstacle = plan.blockedObstacle + plan.blockedObstacleNearby;
  const blockerSummary = Object.entries(plan.tunnelFailuresByBlocker)
    .map(([key, value]) => `${key} ${value}`)
    .join(" · ");
  const hasPlan = plan.groundPieces > 0 || plan.tunnelPieces > 0 || plan.surface > 0;

  return (
    <>
      <button
        className={styles.button}
        onClick={() => setOpen(value => !value)}
        title="CityMaker"
      >
        CM
      </button>
      {open && (
        <div className={styles.panel}>
          <div className={styles.title}>CityMaker 自动路网</div>
          <div className={styles.statusRow}>
            <span className={styles.state}>{label}</span>
            <span className={styles.meta}>
              {state.processed}/{state.total}
            </span>
          </div>
          <div className={styles.bar}>
            <div className={styles.fill} style={{ width: `${percent}%` }} />
          </div>
          <div className={styles.meta}>
            成功 {state.built} · 失败 {state.failed} · 已建路段 {state.ledger}
          </div>
          {hasPlan && (
            <div className={styles.planBox}>
              <div>
                规划：地面 {plan.groundPieces} 件 · 隧道 {plan.tunnelPieces} 件（共{" "}
                {plan.groundPieces + plan.tunnelPieces} 件）
              </div>
              <div>
                受阻：障碍 {blockedObstacle} · 建筑 {plan.blockedBuilding} · 既有路{" "}
                {plan.blockedExistingRoad} · 陡坡 {plan.steep} · 大水域 {plan.bigWater}
                {plan.blockedWaterBank > 0 ? ` · 河岸 ${plan.blockedWaterBank}` : ""}
                {plan.blockedRiver > 0 ? ` · 河流 ${plan.blockedRiver}` : ""}
              </div>
              {plan.tunnelPlanFailures > 0 && (
                <div>
                  隧道方案：计划 {plan.tunnelPlanTotal} · 失败 {plan.tunnelPlanFailures}
                  {blockerSummary ? `（${blockerSummary}）` : ""}
                </div>
              )}
            </div>
          )}
          {state.message && <div className={styles.message}>{state.message}</div>}
          {state.failures.length > 0 && (
            <div className={styles.failures}>
              <div className={styles.failureTitle}>
                失败原因（前 {Math.min(3, state.failures.length)} 条 / 共 {state.failed} 条）
              </div>
              {state.failures.slice(0, 3).map((item, index) => (
                <div key={index} className={styles.failureItem}>
                  {item.prefab} ({item.x1},{item.z1})→({item.x2},{item.z2})：{item.error}
                </div>
              ))}
            </div>
          )}
          <div className={styles.actions}>
            <button
              className={styles.action}
              disabled={busy || state.ledger > 0}
              onClick={() => trigger("CityMaker", "start", "")}
            >
              开始生成
            </button>
            <button
              className={styles.action}
              disabled={!busy}
              onClick={() => trigger("CityMaker", "stop", "")}
            >
              停止
            </button>
          </div>
          <div className={styles.hint}>
            全图分级路网（主 500 m / 次 250 m / 支 125 m）+ 自动隧道；生成时自动暂停游戏，期间可停止。
            已生成过后不再重复生成；如需重来请重开一张新地图。
          </div>
        </div>
      )}
    </>
  );
};
