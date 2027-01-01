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
    services: {
      state: "idle",
      stage: "idle",
      message: "空闲",
      processed: 0,
      total: 0,
      built: 0,
      failed: 0,
      generated: false,
      failures: [],
    },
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

interface ServiceFailureItem {
  prefab: string;
  label: string;
  x: number;
  z: number;
  error: string;
}

interface ServiceState {
  state: string;
  stage: string;
  message: string;
  processed: number;
  total: number;
  built: number;
  failed: number;
  generated: boolean;
  failures: ServiceFailureItem[];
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
  services: ServiceState;
}

const STAGE_LABELS: Record<string, string> = {
  idle: "空闲",
  planning: "规划中",
  demolish: "拆除挡路道路中",
  batch: "批量提交中",
  fallback: "原生回退中",
  build: "建设中",
  services: "建设中",
  stopping: "正在停止",
  done: "已完成",
  cancelled: "已停止",
  failed: "失败",
};

const EMPTY_SERVICE_STATE: ServiceState = {
  state: "idle",
  stage: "idle",
  message: "",
  processed: 0,
  total: 0,
  built: 0,
  failed: 0,
  generated: false,
  failures: [],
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
  services: EMPTY_SERVICE_STATE,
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
    const rawServices = parsed.services ?? {};
    const serviceFailures: ServiceFailureItem[] = Array.isArray(rawServices.failures)
      ? rawServices.failures.map((item: any) => ({
          prefab: String(item.prefab ?? ""),
          label: String(item.label ?? ""),
          x: Number(item.x ?? 0),
          z: Number(item.z ?? 0),
          error: String(item.error ?? ""),
        }))
      : [];
    const services: ServiceState = {
      state: String(rawServices.state ?? "idle"),
      stage: String(rawServices.stage ?? rawServices.state ?? "idle"),
      message: String(rawServices.message ?? ""),
      processed: Number(rawServices.processed ?? 0),
      total: Number(rawServices.total ?? 0),
      built: Number(rawServices.built ?? 0),
      failed: Number(rawServices.failed ?? 0),
      generated: Boolean(rawServices.generated),
      failures: serviceFailures,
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
      demolished: Number(parsed.demolished ?? 0),
      ledgerCorrupt: Boolean(parsed.ledgerCorrupt),
      ledgerCorruptReason: String(parsed.ledgerCorruptReason ?? ""),
      ledgerDirty: Boolean(parsed.ledgerDirty),
      ledgerDirtyReason: String(parsed.ledgerDirtyReason ?? ""),
      ledgerSaveError: String(parsed.ledgerSaveError ?? ""),
      configIssue: String(parsed.configIssue ?? ""),
      failures,
      services,
    };
  } catch {
    return EMPTY_STATE;
  }
}

export const CityMakerTopLeft = () => {
  const [open, setOpen] = useState(false);
  const [tab, setTab] = useState<"roads" | "services">("roads");
  const raw = useValue(PANEL_STATE);
  const state = useMemo<PanelState>(() => parsePanelState(raw), [raw]);

  const roadBusy =
    state.state === "planning" ||
    state.state === "running" ||
    state.state === "stopping";
  const service = state.services;
  const serviceBusy =
    service.state === "planning" ||
    service.state === "running" ||
    service.state === "stopping";
  const busy = roadBusy || serviceBusy;
  const percent = state.total > 0 ? Math.min(100, Math.round((state.processed / state.total) * 100)) : 0;
  const servicePercent =
    service.total > 0 ? Math.min(100, Math.round((service.processed / service.total) * 100)) : 0;
  const label = STAGE_LABELS[state.stage] ?? STAGE_LABELS[state.state] ?? state.state;
  const serviceLabel = STAGE_LABELS[service.stage] ?? STAGE_LABELS[service.state] ?? service.state;
  const built = state.ledger > 0;
  const ledgerBlocked =
    state.ledgerCorrupt || state.ledgerDirty || Boolean(state.ledgerSaveError);

  const alerts = (
    <>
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
    </>
  );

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
            <div className={styles.tabs}>
              <Button
                className={styles.tabButton + (tab === "roads" ? " " + styles.tabActive : "")}
                variant="flat"
                selected={tab === "roads"}
                onSelect={() => setTab("roads")}
              >
                道路
              </Button>
              <Button
                className={styles.tabButton + (tab === "services" ? " " + styles.tabActive : "")}
                variant="flat"
                selected={tab === "services"}
                onSelect={() => setTab("services")}
              >
                公共服务
              </Button>
            </div>

            {tab === "roads" && (
              <>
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
                  {state.message && state.message !== label && (
                    <Tooltip tooltip={state.message} direction="down">
                      <div className={styles.messageLine}>{state.message}</div>
                    </Tooltip>
                  )}
                </div>

                {alerts}

                {!built && (
                  <div className={styles.actions}>
                    <Button
                      className={styles.actionButton}
                      variant="primary"
                      disabled={busy || ledgerBlocked}
                      onSelect={() => trigger("CityMaker", "start", "")}
                      tooltipLabel="开始全图规划并生成道路"
                    >
                      开始生成
                    </Button>
                  </div>
                )}
                {!built && (
                  <div className={styles.singleLine + " " + styles.hint}>
                    参数在 选项 → city-maker 中调整。
                  </div>
                )}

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
              </>
            )}

            {tab === "services" && (
              <>
                <div className={styles.statusCard}>
                  <PanelSectionRow
                    className={styles.statusRow}
                    left={serviceLabel}
                    right={`${service.processed} / ${service.total}`}
                  />
                  <div className={styles.progressTrack}>
                    <div className={styles.progressFill} style={{ width: `${servicePercent}%` }} />
                  </div>
                  <PanelSectionRow
                    className={styles.statusRow}
                    left="成功 / 失败"
                    right={`${service.built} / ${service.failed}`}
                  />
                  <PanelSectionRow
                    className={styles.statusRow}
                    left="已建公共服务"
                    right={String(service.built)}
                  />
                  {service.message && service.message !== serviceLabel && (
                    <Tooltip tooltip={service.message} direction="down">
                      <div className={styles.messageLine}>{service.message}</div>
                    </Tooltip>
                  )}
                </div>

                {alerts}

                {!service.generated && built && (
                  <div className={styles.actions}>
                    <Button
                      className={styles.actionButton}
                      variant="primary"
                      disabled={busy || ledgerBlocked}
                      onSelect={() => trigger("CityMaker", "startServices", "")}
                      tooltipLabel="沿普通地面道路按各建筑类型的间隔生成公共服务建筑"
                    >
                      开始生成公共服务
                    </Button>
                  </div>
                )}
                {!service.generated && !built && (
                  <div className={styles.singleLine + " " + styles.hint}>
                    请先在「道路」页生成道路。
                  </div>
                )}
                {!service.generated && built && (
                  <Tooltip
                    tooltip="诊所、医院、火葬场、小学、中学、大学、消防站、警察局、公园、广播电视塔、地下停车场各自按独立间隔沿普通地面道路放置，只建清单内建筑；间隔在 选项 → city-maker 中调整。"
                    direction="down"
                  >
                    <div className={styles.singleLine + " " + styles.hint}>
                      每种建筑按各自间隔放置，间隔在 选项 → city-maker 中调整。
                    </div>
                  </Tooltip>
                )}
                {service.generated && (
                  <div className={styles.singleLine + " " + styles.hint}>
                    如需重新生成请新开地图。
                  </div>
                )}

                {service.failures.length > 0 && (
                  <PanelFoldout header={`失败摘要（${service.failed}）`} initialExpanded={service.failed > 0}>
                    {service.failures.slice(0, 3).map((item, index) => {
                      const name = item.label ? `${item.label} ${item.prefab}` : item.prefab;
                      const line = `${name} (${item.x},${item.z})：${item.error}`;
                      return (
                        <Tooltip key={index} tooltip={line} direction="right">
                          <div className={styles.singleLine + " " + styles.failureItem}>{line}</div>
                        </Tooltip>
                      );
                    })}
                  </PanelFoldout>
                )}
              </>
            )}
          </div>
        </Panel>
      )}
    </div>
  );
};
