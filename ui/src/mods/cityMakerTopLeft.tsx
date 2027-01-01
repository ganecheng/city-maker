import React, { useMemo, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { Button, Panel, PanelFoldout, PanelSectionRow, Tooltip } from "cs2/ui";
import styles from "./cityMakerTopLeft.module.scss";

const PANEL_STATE = bindValue<string>(
  "CityMaker",
  "panelState",
  JSON.stringify({
    state: "idle",
    stage: "idle",
    message: "空闲",
    processed: 0,
    total: 0,
    built: 0,
    failed: 0,
    ledger: 0,
    demolished: 0,
    ledgerCorrupt: false,
    ledgerCorruptReason: "",
    ledgerDirty: false,
    ledgerDirtyReason: "",
    ledgerSaveError: "",
    configIssue: "",
    failures: [],
  }),
);

interface FailureItem {
  prefab: string;
  x1: number;
  z1: number;
  x2: number;
  z2: number;
  error: string;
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
  demolished: number;
  ledgerCorrupt: boolean;
  ledgerCorruptReason: string;
  ledgerDirty: boolean;
  ledgerDirtyReason: string;
  ledgerSaveError: string;
  configIssue: string;
  failures: FailureItem[];
}

const STAGE_LABELS: Record<string, string> = {
  idle: "空闲",
  planning: "规划中",
  demolish: "拆除挡路道路中",
  batch: "批量提交中",
  fallback: "原生回退中",
  build: "建设中",
  stopping: "正在停止",
  done: "已完成",
  cancelled: "已停止",
  failed: "失败",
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
  demolished: 0,
  ledgerCorrupt: false,
  ledgerCorruptReason: "",
  ledgerDirty: false,
  ledgerDirtyReason: "",
  ledgerSaveError: "",
  configIssue: "",
  failures: [],
};

function parsePanelState(raw: string): PanelState {
  try {
    const parsed = JSON.parse(raw);
    const failures: FailureItem[] = Array.isArray(parsed.failures)
      ? parsed.failures.map((item: any) => ({
          prefab: String(item.prefab ?? ""),
          x1: Number(item.x1 ?? 0),
          z1: Number(item.z1 ?? 0),
          x2: Number(item.x2 ?? 0),
          z2: Number(item.z2 ?? 0),
          error: String(item.error ?? ""),
        }))
      : [];
    return {
      state: String(parsed.state ?? "idle"),
      stage: String(parsed.stage ?? parsed.state ?? "idle"),
      message: String(parsed.message ?? ""),
      processed: Number(parsed.processed ?? 0),
      total: Number(parsed.total ?? 0),
      built: Number(parsed.built ?? 0),
      failed: Number(parsed.failed ?? 0),
      ledger: Number(parsed.ledger ?? 0),
      demolished: Number(parsed.demolished ?? 0),
      ledgerCorrupt: Boolean(parsed.ledgerCorrupt),
      ledgerCorruptReason: String(parsed.ledgerCorruptReason ?? ""),
      ledgerDirty: Boolean(parsed.ledgerDirty),
      ledgerDirtyReason: String(parsed.ledgerDirtyReason ?? ""),
      ledgerSaveError: String(parsed.ledgerSaveError ?? ""),
      configIssue: String(parsed.configIssue ?? ""),
      failures,
    };
  } catch {
    return EMPTY_STATE;
  }
}

export const CityMakerTopLeft = () => {
  const [open, setOpen] = useState(false);
  const raw = useValue(PANEL_STATE);
  const state = useMemo<PanelState>(() => parsePanelState(raw), [raw]);

  const busy =
    state.state === "planning" ||
    state.state === "running" ||
    state.state === "stopping";
  const percent = state.total > 0 ? Math.min(100, Math.round((state.processed / state.total) * 100)) : 0;
  const label = STAGE_LABELS[state.stage] ?? STAGE_LABELS[state.state] ?? state.state;

  return (
    <div className={styles.root}>
      <Button
        className={styles.cmButton}
        variant="floating"
        onSelect={() => setOpen(value => !value)}
        tooltipLabel="city-maker"
      >
        CM
      </Button>
      {open && (
        <Panel
          className={styles.panel}
          header={<span className={styles.panelTitle}>city-maker</span>}
          onClose={() => setOpen(false)}
          draggable
          initialPosition={{ x: 0.01, y: 0.05 }}
        >
          <div className={styles.panelScroll}>
            <div className={styles.statusCard}>
              <PanelSectionRow
                className={styles.statusRow}
                left={label}
                right={`${state.processed} / ${state.total}`}
              />
              <div className={styles.progressTrack}>
                <div className={styles.progressFill} style={{ width: `${percent}%` }} />
              </div>
              <PanelSectionRow
                className={styles.statusRow}
                left="成功 / 失败"
                right={`${state.built} / ${state.failed}`}
              />
              <PanelSectionRow
                className={styles.statusRow}
                left="已建路段"
                right={String(state.ledger)}
              />
              {state.demolished > 0 && (
                <PanelSectionRow
                  className={styles.statusRow}
                  left="已拆道路"
                  right={String(state.demolished)}
                />
              )}
              {state.message && (
                <Tooltip tooltip={state.message} direction="down">
                  <div className={styles.messageLine}>{state.message}</div>
                </Tooltip>
              )}
            </div>

            {state.ledgerCorrupt && (
              <Tooltip tooltip={state.ledgerCorruptReason || "当前城市账本损坏，已阻止生成"} direction="down">
                <div className={styles.singleLine + " " + styles.alert + " " + styles.alertDanger}>
                  账本损坏，已阻止生成；请检查账本或备份文件
                </div>
              </Tooltip>
            )}
            {state.ledgerDirty && (
              <Tooltip tooltip={state.ledgerDirtyReason || "上次账本未完成保存"} direction="down">
                <div className={styles.singleLine + " " + styles.alert + " " + styles.alertWarning}>
                  账本上次保存未完成，已阻止再次生成
                </div>
              </Tooltip>
            )}
            {state.ledgerSaveError && (
              <Tooltip tooltip={state.ledgerSaveError} direction="down">
                <div className={styles.singleLine + " " + styles.alert + " " + styles.alertDanger}>
                  账本保存失败，已阻止再次生成
                </div>
              </Tooltip>
            )}
            {state.configIssue && (
              <Tooltip tooltip={state.configIssue} direction="down">
                <div className={styles.singleLine + " " + styles.alert + " " + styles.alertWarning}>
                  配置异常：{state.configIssue}
                </div>
              </Tooltip>
            )}

            {state.ledgerDirty && !state.ledgerCorrupt && (
              <div className={styles.singleAction}>
                <Button
                  className={styles.clearButton}
                  variant="flat"
                  onSelect={() => trigger("CityMaker", "clearLedgerDirty", "")}
                  tooltipLabel="确认已检查账本，并删除遗留的未完成保存标记"
                >
                  清除未完成标记
                </Button>
              </div>
            )}

            <div className={styles.actions}>
              <Button
                className={styles.actionButton}
                variant="primary"
                disabled={busy || state.ledger > 0 || state.ledgerCorrupt || state.ledgerDirty || Boolean(state.ledgerSaveError)}
                onSelect={() => trigger("CityMaker", "start", "")}
                tooltipLabel="开始全图规划并生成道路"
              >
                开始生成
              </Button>
              <Button
                className={styles.actionButton}
                variant="flat"
                disabled={!busy}
                onSelect={() => trigger("CityMaker", "stop", "")}
                tooltipLabel="停止当前生成任务"
              >
                停止
              </Button>
            </div>
            <div className={styles.singleLine + " " + styles.hint}>
              参数在 选项 → city-maker 中调整；生成后需重开新地图才能再次生成。
            </div>

            {state.failures.length > 0 && (
              <PanelFoldout header={`失败摘要（${state.failed}）`} initialExpanded={state.failed > 0}>
                {state.failures.slice(0, 3).map((item, index) => {
                  const line = `${item.prefab} (${item.x1},${item.z1})→(${item.x2},${item.z2})：${item.error}`;
                  return (
                    <Tooltip key={index} tooltip={line} direction="right">
                      <div className={styles.singleLine + " " + styles.failureItem}>{line}</div>
                    </Tooltip>
                  );
                })}
              </PanelFoldout>
            )}
          </div>
        </Panel>
      )}
    </div>
  );
};
