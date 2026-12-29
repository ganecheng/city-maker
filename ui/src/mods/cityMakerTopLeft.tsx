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

interface PanelState {
  state: string;
  message: string;
  processed: number;
  total: number;
  built: number;
  failed: number;
  ledger: number;
  failures: FailureItem[];
}

const STATE_LABELS: Record<string, string> = {
  idle: "空闲",
  planning: "规划中",
  running: "建设中",
  stopping: "正在停止",
  cleaning: "清理旧路",
  done: "已完成",
  cancelled: "已停止",
  failed: "失败",
};

const EMPTY_STATE: PanelState = {
  state: "idle",
  message: "",
  processed: 0,
  total: 0,
  built: 0,
  failed: 0,
  ledger: 0,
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
      return {
        state: String(parsed.state ?? "idle"),
        message: String(parsed.message ?? ""),
        processed: Number(parsed.processed ?? 0),
        total: Number(parsed.total ?? 0),
        built: Number(parsed.built ?? 0),
        failed: Number(parsed.failed ?? 0),
        ledger: Number(parsed.ledger ?? 0),
        failures,
      };
    } catch {
      return EMPTY_STATE;
    }
  }, [raw]);

  const busy =
    state.state === "planning" ||
    state.state === "running" ||
    state.state === "stopping" ||
    state.state === "cleaning";
  const percent = state.total > 0 ? Math.min(100, Math.round((state.processed / state.total) * 100)) : 0;
  const label = STATE_LABELS[state.state] ?? state.state;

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
            <button
              className={styles.action}
              disabled={state.state === "cleaning"}
              onClick={() => trigger("CityMaker", "regenerate", "")}
            >
              重新生成
            </button>
          </div>
          <div className={styles.hint}>
            全图分级路网（主 500 m / 次 250 m / 支 125 m）+ 自动隧道；生成时自动暂停游戏，期间可停止。
          </div>
        </div>
      )}
    </>
  );
};
