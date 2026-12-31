import React, { useEffect, useMemo, useState } from "react";
import { bindValue, trigger, useValue } from "cs2/api";
import { getModule } from "cs2/modding";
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
  }),
);

const CONFIG_STATE = bindValue<string>("CityMaker", "configState", "{}");

interface PlanConfig {
  primary: number;
  secondary: number;
  local: number;
  maxTerrainSlope: number;
  waterDepth: number;
  maxWaterWidth: number;
  crossingSpacing: number;
  sampleStep: number;
  buildingClearance: number;
  avoidBuildings: boolean;
  allowSteepCorridor: boolean;
  junctionClearance: number;
  edgeMargin: number;
  obstacleClearance: number;
  riverBankClearance: number;
}

const DEFAULT_CONFIG: PlanConfig = {
  primary: 800,
  secondary: 400,
  local: 200,
  maxTerrainSlope: 0.18,
  waterDepth: 0.3,
  maxWaterWidth: 600,
  crossingSpacing: 600,
  sampleStep: 15,
  buildingClearance: 2,
  avoidBuildings: true,
  allowSteepCorridor: true,
  junctionClearance: 44,
  edgeMargin: 600,
  obstacleClearance: 8,
  riverBankClearance: 8,
};

type NumericConfigKey = Exclude<keyof PlanConfig, "avoidBuildings" | "allowSteepCorridor">;

const NUMERIC_CONFIG_FIELDS: {
  key: NumericConfigKey;
  label: string;
  hint: string;
  step?: string;
}[] = [
  { key: "primary", label: "主路间距 (m)", hint: "主路网格间距，对应 XL Road Divided（8 车道）" },
  { key: "secondary", label: "次路间距 (m)", hint: "次路网格间距，对应 Large Road Divided（6 车道）" },
  { key: "local", label: "支路间距 (m)", hint: "支路网格间距，对应 Large Road（6 车道）" },
  { key: "maxTerrainSlope", label: "最大坡度", hint: "地形坡度超过此值的网格边跳过（预制体上限 0.2）", step: "0.01" },
  { key: "junctionClearance", label: "路口留距 (m)", hint: "隧道坡道/洞口与网格路口的最小基础距离" },
  { key: "edgeMargin", label: "地图边缘留距 (m)", hint: "网格与地图边界保持的内缩距离" },
  { key: "obstacleClearance", label: "障碍净距 (m)", hint: "道路与高速/铁路/输电线的额外净距" },
  { key: "riverBankClearance", label: "河岸净距 (m)", hint: "道路与河岸/水岸的额外净距" },
  { key: "crossingSpacing", label: "下穿点间隔 (m)", hint: "同一障碍走廊内下穿点的期望间隔，最小间距为其 0.6 倍" },
  { key: "sampleStep", label: "采样步长 (m)", hint: "沿网格线探测水域的采样步长" },
  { key: "waterDepth", label: "水域深度阈值 (m)", hint: "水深超过此值判定为水域", step: "0.1" },
  { key: "maxWaterWidth", label: "最大河流宽 (m)", hint: "可作为河流下穿的最大水域短轴宽度" },
  { key: "buildingClearance", label: "建筑净距 (m)", hint: "道路与建筑物保持的额外净距" },
];

function parseConfig(raw: string): PlanConfig {
  try {
    const parsed = JSON.parse(raw);
    const num = (key: NumericConfigKey): number => {
      const value = Number(parsed[key]);
      return Number.isFinite(value) && parsed[key] !== undefined && parsed[key] !== null
        ? value
        : DEFAULT_CONFIG[key];
    };
    const bool = (key: "avoidBuildings" | "allowSteepCorridor"): boolean =>
      typeof parsed[key] === "boolean" ? parsed[key] : DEFAULT_CONFIG[key];
    return {
      primary: num("primary"),
      secondary: num("secondary"),
      local: num("local"),
      maxTerrainSlope: num("maxTerrainSlope"),
      waterDepth: num("waterDepth"),
      maxWaterWidth: num("maxWaterWidth"),
      crossingSpacing: num("crossingSpacing"),
      sampleStep: num("sampleStep"),
      buildingClearance: num("buildingClearance"),
      avoidBuildings: bool("avoidBuildings"),
      allowSteepCorridor: bool("allowSteepCorridor"),
      junctionClearance: num("junctionClearance"),
      edgeMargin: num("edgeMargin"),
      obstacleClearance: num("obstacleClearance"),
      riverBankClearance: num("riverBankClearance"),
    };
  } catch {
    return { ...DEFAULT_CONFIG };
  }
}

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
  blockedShoreBigWater: number;
  demolitions: number;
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
  demolish: "拆除挡路道路中",
  batch: "批量提交中",
  fallback: "原生回退中",
  build: "建设中",
  stopping: "正在停止",
  done: "已完成",
  cancelled: "已停止",
  failed: "失败",
};

interface VanillaCheckboxProps {
  checked?: boolean;
  disabled?: boolean;
  className?: string;
  onChange?: (value: boolean) => void;
}

function resolveVanillaCheckbox(): React.ComponentType<VanillaCheckboxProps> | null {
  try {
    const component = getModule("game-ui/common/input/toggle/checkbox/checkbox.tsx", "Checkbox");
    if (typeof component === "function" || (component !== null && typeof component === "object")) {
      return component as React.ComponentType<VanillaCheckboxProps>;
    }
  } catch {
    // 游戏内部模块路径变更时回退到自绘复选框
  }
  return null;
}

const VanillaCheckbox = resolveVanillaCheckbox();

const ToggleControl = ({
  checked,
  onChange,
}: {
  checked: boolean;
  onChange: (value: boolean) => void;
}) => {
  if (VanillaCheckbox) {
    return <VanillaCheckbox checked={checked} onChange={onChange} className={styles.checkboxToggle} />;
  }
  return (
    <button
      type="button"
      className={`${styles.checkboxToggle} ${styles.checkboxFallback}`}
      onClick={event => {
        event.stopPropagation();
        onChange(!checked);
      }}
    >
      <span className={styles.fallbackMark}>{checked ? "✓" : ""}</span>
    </button>
  );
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
  blockedShoreBigWater: 0,
  demolitions: 0,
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

function parsePanelState(raw: string): PanelState {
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
      blockedShoreBigWater: Number(rawPlan.blockedShoreBigWater ?? 0),
      demolitions: Number(rawPlan.demolitions ?? 0),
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
}

export const CityMakerTopLeft = () => {
  const [open, setOpen] = useState(false);
  const raw = useValue(PANEL_STATE);
  const rawConfig = useValue(CONFIG_STATE);
  const serverConfig = useMemo(() => parseConfig(rawConfig), [rawConfig]);
  const [draftConfig, setDraftConfig] = useState<PlanConfig>(serverConfig);

  useEffect(() => {
    setDraftConfig(serverConfig);
  }, [serverConfig]);

  const state = useMemo<PanelState>(() => parsePanelState(raw), [raw]);

  const updateConfig = (key: NumericConfigKey, value: number) => {
    setDraftConfig(prev => ({ ...prev, [key]: value }));
  };
  const updateConfigBool = (key: "avoidBuildings" | "allowSteepCorridor", value: boolean) => {
    setDraftConfig(prev => ({ ...prev, [key]: value }));
  };
  const saveConfig = () => {
    trigger("CityMaker", "setConfig", JSON.stringify(draftConfig));
  };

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
    <div className={styles.root}>
      <Button
        className={styles.cmButton}
        variant="round"
        onSelect={() => setOpen(value => !value)}
        tooltipLabel="CityMaker 自动路网"
      >
        CM
      </Button>
      {open && (
        <Panel
          className={styles.panel}
          header="CityMaker 自动路网"
          onClose={() => setOpen(false)}
          draggable
          initialPosition={{ x: 0.01, y: 0.05 }}
        >
          <div className={styles.panelScroll}>
            <PanelSectionRow left={label} right={`${state.processed} / ${state.total}`} />
            <div className={styles.progressTrack}>
              <div className={styles.progressFill} style={{ width: `${percent}%` }} />
            </div>
            <PanelSectionRow left="成功 / 失败" right={`${state.built} / ${state.failed}`} />
            <PanelSectionRow left="已建路段" right={String(state.ledger)} />
            {state.message && <div className={styles.message}>{state.message}</div>}

            {hasPlan && (
              <PanelFoldout header="规划统计" initialExpanded>
                <PanelSectionRow
                  left="规划构件"
                  right={`地面 ${plan.groundPieces} · 隧道 ${plan.tunnelPieces}（共 ${
                    plan.groundPieces + plan.tunnelPieces
                  } 件）`}
                />
                <PanelSectionRow left="受阻：障碍" right={String(blockedObstacle)} />
                <PanelSectionRow left="受阻：建筑" right={String(plan.blockedBuilding)} />
                <PanelSectionRow left="受阻：既有路" right={String(plan.blockedExistingRoad)} />
                <PanelSectionRow left="受阻：陡坡" right={String(plan.steep)} />
                <PanelSectionRow left="受阻：大水域" right={String(plan.bigWater)} />
                <PanelSectionRow
                  left="受阻：河岸 / 河流"
                  right={`${plan.blockedWaterBank} / ${plan.blockedRiver}`}
                />
                <PanelSectionRow left="岸线大水域候选" right={String(plan.blockedShoreBigWater)} />
                <PanelSectionRow left="拆除挡路道路" right={String(plan.demolitions)} />
                <PanelSectionRow
                  left="隧道方案"
                  right={`计划 ${plan.tunnelPlanTotal} · 失败 ${plan.tunnelPlanFailures}`}
                  tooltip={blockerSummary || "没有隧道方案失败"}
                />
                {plan.tunnelPlanFailures > 0 && blockerSummary && (
                  <div className={styles.blockerSummary}>{blockerSummary}</div>
                )}
              </PanelFoldout>
            )}

            {state.failures.length > 0 && (
              <PanelFoldout
                header={`失败原因（前 ${Math.min(3, state.failures.length)} 条 / 共 ${state.failed} 条）`}
                initialExpanded
              >
                {state.failures.slice(0, 3).map((item, index) => (
                  <div key={index} className={styles.failureItem}>
                    {item.prefab} ({item.x1},{item.z1})→({item.x2},{item.z2})：{item.error}
                  </div>
                ))}
              </PanelFoldout>
            )}

            <div className={styles.actions}>
              <Button
                className={styles.actionButton}
                variant="primary"
                disabled={busy || state.ledger > 0}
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
            <div className={styles.hint}>
              全图分级路网（主 {draftConfig.primary} m / 次 {draftConfig.secondary} m / 支{" "}
              {draftConfig.local} m）+ 自动隧道；生成时自动暂停游戏，期间可停止。已生成过后不再
              重复生成；如需重来请重开一张新地图。
            </div>

            <PanelFoldout header="参数设置（保存后下次生成生效）" initialExpanded>
              <div className={styles.toggleGroup}>
                {(
                  [
                    {
                      key: "allowSteepCorridor" as const,
                      title: "允许隧道走廊跨陡坡",
                      hint: "allowSteepCorridor · 允许隧道走廊跨度包含陡坡",
                    },
                    {
                      key: "avoidBuildings" as const,
                      title: "避开建筑与设施",
                      hint: "avoidBuildings · 路网与隧道避开建筑和设施",
                    },
                  ]
                ).map(item => {
                  const checked = draftConfig[item.key];
                  return (
                    <div
                      key={item.key}
                      className={`${styles.toggleRow} ${checked ? styles.toggleRowOn : ""}`}
                      onClick={() => updateConfigBool(item.key, !checked)}
                    >
                      <ToggleControl
                        checked={checked}
                        onChange={value => updateConfigBool(item.key, value)}
                      />
                      <div className={styles.toggleText}>
                        <span className={styles.toggleTitle}>{item.title}</span>
                        <span className={styles.toggleHint}>{item.hint}</span>
                      </div>
                      <span
                        className={`${styles.stateBadge} ${checked ? styles.stateOn : styles.stateOff}`}
                      >
                        {checked ? "开" : "关"}
                      </span>
                    </div>
                  );
                })}
              </div>
              <div className={styles.configGrid}>
                {NUMERIC_CONFIG_FIELDS.map(field => (
                  <label key={field.key} className={styles.configField}>
                    <Tooltip tooltip={field.hint} direction="right">
                      <span className={styles.configLabel}>{field.label}</span>
                    </Tooltip>
                    <input
                      className={styles.configInput}
                      type="number"
                      step={field.step ?? "1"}
                      value={draftConfig[field.key]}
                      onChange={event => updateConfig(field.key, Number(event.target.value))}
                    />
                  </label>
                ))}
              </div>
              <div className={styles.configActions}>
                <Button
                  className={styles.actionButton}
                  variant="primary"
                  onSelect={saveConfig}
                  tooltipLabel="保存参数到 config.json"
                >
                  保存参数
                </Button>
                <Button
                  className={styles.actionButton}
                  variant="flat"
                  onSelect={() => setDraftConfig({ ...DEFAULT_CONFIG })}
                  tooltipLabel="将表单恢复为默认值（点击保存后生效）"
                >
                  恢复默认值
                </Button>
              </div>
              <Tooltip tooltip="保存在 ModsData/CityMaker/config.json；外部修改约 1 秒内自动读入" direction="down">
                <div className={styles.configHint}>
                  保存在 ModsData/CityMaker/config.json；外部修改会自动读入。
                </div>
              </Tooltip>
            </PanelFoldout>
          </div>
        </Panel>
      )}
    </div>
  );
};
