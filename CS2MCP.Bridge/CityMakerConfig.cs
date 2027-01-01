using System;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace CS2MCP
{
    /// <summary>
    /// Persistent planner defaults for city-maker. Stored in
    /// ModsData/CityMaker/config.json, read by /plan/city when a query
    /// parameter is omitted, and read/written by the in-game CM panel.
    /// </summary>
    public sealed class CityMakerConfig
    {
        public const int CurrentVersion = 20;
        public static string LastIssue { get; private set; } = "";
        private static bool s_SuppressIssueClear;

        public static void SetIssueClearSuppressed(bool value)
        {
            s_SuppressIssueClear = value;
        }

        public int Primary = 800;
        public int Secondary = 400;
        public int Local = 200;
        public float MaxTerrainSlope = 0.18f;
        public float WaterDepth = 0.3f;
        public float MaxWaterWidth = 600f;
        public float CrossingSpacing = 400f;
        public float SampleStep = 15f;
        public float BuildingClearance = 2f;
        public bool AvoidBuildings = true;
        public bool AllowSteepCorridor = true;
        public float JunctionClearance = 44f;
        public float EdgeMargin = 600f;
        public float ObstacleClearance = 8f;
        public float RiverBankClearance = 8f;
        public int ServiceClinicSpacing = CityMakerServiceTypes.DefaultClinicSpacing;
        public int ServiceHospitalSpacing = CityMakerServiceTypes.DefaultHospitalSpacing;
        public int ServiceCrematoriumSpacing = CityMakerServiceTypes.DefaultCrematoriumSpacing;
        public int ServiceElementarySchoolSpacing = CityMakerServiceTypes.DefaultElementarySchoolSpacing;
        public int ServiceHighSchoolSpacing = CityMakerServiceTypes.DefaultHighSchoolSpacing;
        public int ServiceUniversitySpacing = CityMakerServiceTypes.DefaultUniversitySpacing;
        public int ServiceFireStationSpacing = CityMakerServiceTypes.DefaultFireStationSpacing;
        public int ServicePoliceStationSpacing = CityMakerServiceTypes.DefaultPoliceStationSpacing;
        public int ServiceParkSpacing = CityMakerServiceTypes.DefaultParkSpacing;
        public int ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
        public int ServiceUndergroundParkingSpacing = CityMakerServiceTypes.DefaultUndergroundParkingSpacing;

        public static string ConfigPath
        {
            get
            {
                return Path.Combine(
                    Application.persistentDataPath,
                    "ModsData",
                    "CityMaker",
                    "config.json");
            }
        }

        public CityMakerConfig Clone()
        {
            return new CityMakerConfig
            {
                Primary = Primary,
                Secondary = Secondary,
                Local = Local,
                MaxTerrainSlope = MaxTerrainSlope,
                WaterDepth = WaterDepth,
                MaxWaterWidth = MaxWaterWidth,
                CrossingSpacing = CrossingSpacing,
                SampleStep = SampleStep,
                BuildingClearance = BuildingClearance,
                AvoidBuildings = AvoidBuildings,
                AllowSteepCorridor = AllowSteepCorridor,
                JunctionClearance = JunctionClearance,
                EdgeMargin = EdgeMargin,
                ObstacleClearance = ObstacleClearance,
                RiverBankClearance = RiverBankClearance,
                ServiceClinicSpacing = ServiceClinicSpacing,
                ServiceHospitalSpacing = ServiceHospitalSpacing,
                ServiceCrematoriumSpacing = ServiceCrematoriumSpacing,
                ServiceElementarySchoolSpacing = ServiceElementarySchoolSpacing,
                ServiceHighSchoolSpacing = ServiceHighSchoolSpacing,
                ServiceUniversitySpacing = ServiceUniversitySpacing,
                ServiceFireStationSpacing = ServiceFireStationSpacing,
                ServicePoliceStationSpacing = ServicePoliceStationSpacing,
                ServiceParkSpacing = ServiceParkSpacing,
                ServiceRadioTowerSpacing = ServiceRadioTowerSpacing,
                ServiceUndergroundParkingSpacing = ServiceUndergroundParkingSpacing,
            };
        }

        public int GetServiceSpacing(string configKey)
        {
            switch (configKey)
            {
                case "serviceClinicSpacing": return ServiceClinicSpacing;
                case "serviceHospitalSpacing": return ServiceHospitalSpacing;
                case "serviceCrematoriumSpacing": return ServiceCrematoriumSpacing;
                case "serviceElementarySchoolSpacing": return ServiceElementarySchoolSpacing;
                case "serviceHighSchoolSpacing": return ServiceHighSchoolSpacing;
                case "serviceUniversitySpacing": return ServiceUniversitySpacing;
                case "serviceFireStationSpacing": return ServiceFireStationSpacing;
                case "servicePoliceStationSpacing": return ServicePoliceStationSpacing;
                case "serviceParkSpacing": return ServiceParkSpacing;
                case "serviceRadioTowerSpacing": return ServiceRadioTowerSpacing;
                case "serviceUndergroundParkingSpacing": return ServiceUndergroundParkingSpacing;
                default: return 0;
            }
        }

        public bool Sanitize()
        {
            int oldPrimary = Primary;
            int oldSecondary = Secondary;
            int oldLocal = Local;
            float oldSlope = MaxTerrainSlope;
            float oldWaterDepth = WaterDepth;
            float oldMaxWaterWidth = MaxWaterWidth;
            float oldCrossingSpacing = CrossingSpacing;
            float oldSampleStep = SampleStep;
            float oldBuildingClearance = BuildingClearance;
            float oldJunctionClearance = JunctionClearance;
            float oldEdgeMargin = EdgeMargin;
            float oldObstacleClearance = ObstacleClearance;
            float oldRiverBankClearance = RiverBankClearance;
            int oldServiceClinicSpacing = ServiceClinicSpacing;
            int oldServiceHospitalSpacing = ServiceHospitalSpacing;
            int oldServiceCrematoriumSpacing = ServiceCrematoriumSpacing;
            int oldServiceElementarySchoolSpacing = ServiceElementarySchoolSpacing;
            int oldServiceHighSchoolSpacing = ServiceHighSchoolSpacing;
            int oldServiceUniversitySpacing = ServiceUniversitySpacing;
            int oldServiceFireStationSpacing = ServiceFireStationSpacing;
            int oldServicePoliceStationSpacing = ServicePoliceStationSpacing;
            int oldServiceParkSpacing = ServiceParkSpacing;
            int oldServiceRadioTowerSpacing = ServiceRadioTowerSpacing;
            int oldServiceUndergroundParkingSpacing = ServiceUndergroundParkingSpacing;

            Primary = CityPlanLimits.ClampPrimary(Primary);
            Secondary = CityPlanLimits.ClampSecondary(Secondary);
            Local = CityPlanLimits.ClampLocal(Local);
            if (Primary == 0 && Secondary == 0 && Local == 0)
            {
                Primary = 800;
                Secondary = 400;
                Local = 200;
            }
            MaxTerrainSlope = Clamp(MaxTerrainSlope,
                CityPlanLimits.MinTerrainSlope, CityPlanLimits.MaxTerrainSlope, 0.18f);
            WaterDepth = IsFinite(WaterDepth)
                ? CityPlanLimits.Clamp(WaterDepth, CityPlanLimits.MinWaterDepth, CityPlanLimits.MaxWaterDepth)
                : 0.3f;
            MaxWaterWidth = IsFinite(MaxWaterWidth)
                ? CityPlanLimits.Clamp(MaxWaterWidth, CityPlanLimits.MinMaxWaterWidth, CityPlanLimits.MaxMaxWaterWidth)
                : 600f;
            CrossingSpacing = Clamp(CrossingSpacing,
                CityPlanLimits.MinCrossingSpacing, CityPlanLimits.MaxCrossingSpacing, 400f);
            SampleStep = Clamp(SampleStep,
                CityPlanLimits.MinSampleStep, CityPlanLimits.MaxSampleStep, 15f);
            BuildingClearance = Clamp(BuildingClearance,
                CityPlanLimits.MinBuildingClearance, CityPlanLimits.MaxBuildingClearance, 2f);
            JunctionClearance = Clamp(JunctionClearance,
                CityPlanLimits.MinJunctionClearance, CityPlanLimits.MaxJunctionClearance, 44f);
            EdgeMargin = Clamp(EdgeMargin,
                CityPlanLimits.MinEdgeMargin, CityPlanLimits.MaxEdgeMargin, 600f);
            ObstacleClearance = Clamp(ObstacleClearance,
                CityPlanLimits.MinObstacleClearance, CityPlanLimits.MaxObstacleClearance, 8f);
            RiverBankClearance = Clamp(RiverBankClearance,
                CityPlanLimits.MinRiverBankClearance, CityPlanLimits.MaxRiverBankClearance, 8f);
            ServiceClinicSpacing = CityPlanLimits.ClampServiceSpacing(ServiceClinicSpacing);
            ServiceHospitalSpacing = CityPlanLimits.ClampServiceSpacing(ServiceHospitalSpacing);
            ServiceCrematoriumSpacing = CityPlanLimits.ClampServiceSpacing(ServiceCrematoriumSpacing);
            ServiceElementarySchoolSpacing = CityPlanLimits.ClampServiceSpacing(ServiceElementarySchoolSpacing);
            ServiceHighSchoolSpacing = CityPlanLimits.ClampServiceSpacing(ServiceHighSchoolSpacing);
            ServiceUniversitySpacing = CityPlanLimits.ClampServiceSpacing(ServiceUniversitySpacing);
            ServiceFireStationSpacing = CityPlanLimits.ClampServiceSpacing(ServiceFireStationSpacing);
            ServicePoliceStationSpacing = CityPlanLimits.ClampServiceSpacing(ServicePoliceStationSpacing);
            ServiceParkSpacing = CityPlanLimits.ClampServiceSpacing(ServiceParkSpacing);
            ServiceRadioTowerSpacing = CityPlanLimits.ClampServiceSpacing(ServiceRadioTowerSpacing);
            ServiceUndergroundParkingSpacing = CityPlanLimits.ClampServiceSpacing(ServiceUndergroundParkingSpacing);

            return Primary != oldPrimary || Secondary != oldSecondary || Local != oldLocal
                || MaxTerrainSlope != oldSlope || WaterDepth != oldWaterDepth
                || MaxWaterWidth != oldMaxWaterWidth || CrossingSpacing != oldCrossingSpacing
                || SampleStep != oldSampleStep || BuildingClearance != oldBuildingClearance
                || JunctionClearance != oldJunctionClearance || EdgeMargin != oldEdgeMargin
                || ObstacleClearance != oldObstacleClearance || RiverBankClearance != oldRiverBankClearance
                || ServiceClinicSpacing != oldServiceClinicSpacing
                || ServiceHospitalSpacing != oldServiceHospitalSpacing
                || ServiceCrematoriumSpacing != oldServiceCrematoriumSpacing
                || ServiceElementarySchoolSpacing != oldServiceElementarySchoolSpacing
                || ServiceHighSchoolSpacing != oldServiceHighSchoolSpacing
                || ServiceUniversitySpacing != oldServiceUniversitySpacing
                || ServiceFireStationSpacing != oldServiceFireStationSpacing
                || ServicePoliceStationSpacing != oldServicePoliceStationSpacing
                || ServiceParkSpacing != oldServiceParkSpacing
                || ServiceRadioTowerSpacing != oldServiceRadioTowerSpacing
                || ServiceUndergroundParkingSpacing != oldServiceUndergroundParkingSpacing;
        }

        public JObject ToJObject()
        {
            return new JObject
            {
                ["version"] = CurrentVersion,
                ["primary"] = Primary,
                ["secondary"] = Secondary,
                ["local"] = Local,
                ["maxTerrainSlope"] = Math.Round(MaxTerrainSlope, 4),
                ["waterDepth"] = Math.Round(WaterDepth, 3),
                ["maxWaterWidth"] = Math.Round(MaxWaterWidth, 2),
                ["crossingSpacing"] = Math.Round(CrossingSpacing, 2),
                ["sampleStep"] = Math.Round(SampleStep, 2),
                ["buildingClearance"] = Math.Round(BuildingClearance, 2),
                ["avoidBuildings"] = AvoidBuildings,
                ["allowSteepCorridor"] = AllowSteepCorridor,
                ["junctionClearance"] = Math.Round(JunctionClearance, 2),
                ["edgeMargin"] = Math.Round(EdgeMargin, 2),
                ["obstacleClearance"] = Math.Round(ObstacleClearance, 2),
                ["riverBankClearance"] = Math.Round(RiverBankClearance, 2),
                ["serviceClinicSpacing"] = ServiceClinicSpacing,
                ["serviceHospitalSpacing"] = ServiceHospitalSpacing,
                ["serviceCrematoriumSpacing"] = ServiceCrematoriumSpacing,
                ["serviceElementarySchoolSpacing"] = ServiceElementarySchoolSpacing,
                ["serviceHighSchoolSpacing"] = ServiceHighSchoolSpacing,
                ["serviceUniversitySpacing"] = ServiceUniversitySpacing,
                ["serviceFireStationSpacing"] = ServiceFireStationSpacing,
                ["servicePoliceStationSpacing"] = ServicePoliceStationSpacing,
                ["serviceParkSpacing"] = ServiceParkSpacing,
                ["serviceRadioTowerSpacing"] = ServiceRadioTowerSpacing,
                ["serviceUndergroundParkingSpacing"] = ServiceUndergroundParkingSpacing,
            };
        }

        public void Apply(JObject source, bool sanitize = true)
        {
            if (source == null)
            {
                return;
            }
            Primary = ReadInt(source, "primary", Primary);
            Secondary = ReadInt(source, "secondary", Secondary);
            Local = ReadInt(source, "local", Local);
            MaxTerrainSlope = ReadFloat(source, "maxTerrainSlope", MaxTerrainSlope);
            WaterDepth = ReadFloat(source, "waterDepth", WaterDepth);
            MaxWaterWidth = ReadFloat(source, "maxWaterWidth", MaxWaterWidth);
            CrossingSpacing = ReadFloat(source, "crossingSpacing", CrossingSpacing);
            SampleStep = ReadFloat(source, "sampleStep", SampleStep);
            BuildingClearance = ReadFloat(source, "buildingClearance", BuildingClearance);
            AvoidBuildings = ReadBool(source, "avoidBuildings", AvoidBuildings);
            AllowSteepCorridor = ReadBool(source, "allowSteepCorridor", AllowSteepCorridor);
            JunctionClearance = ReadFloat(source, "junctionClearance", JunctionClearance);
            EdgeMargin = ReadFloat(source, "edgeMargin", EdgeMargin);
            ObstacleClearance = ReadFloat(source, "obstacleClearance", ObstacleClearance);
            RiverBankClearance = ReadFloat(source, "riverBankClearance", RiverBankClearance);
            ServiceClinicSpacing = ReadInt(source, "serviceClinicSpacing", ServiceClinicSpacing);
            ServiceHospitalSpacing = ReadInt(source, "serviceHospitalSpacing", ServiceHospitalSpacing);
            ServiceCrematoriumSpacing = ReadInt(source, "serviceCrematoriumSpacing", ServiceCrematoriumSpacing);
            ServiceElementarySchoolSpacing = ReadInt(source, "serviceElementarySchoolSpacing", ServiceElementarySchoolSpacing);
            ServiceHighSchoolSpacing = ReadInt(source, "serviceHighSchoolSpacing", ServiceHighSchoolSpacing);
            ServiceUniversitySpacing = ReadInt(source, "serviceUniversitySpacing", ServiceUniversitySpacing);
            ServiceFireStationSpacing = ReadInt(source, "serviceFireStationSpacing", ServiceFireStationSpacing);
            ServicePoliceStationSpacing = ReadInt(source, "servicePoliceStationSpacing", ServicePoliceStationSpacing);
            ServiceParkSpacing = ReadInt(source, "serviceParkSpacing", ServiceParkSpacing);
            ServiceRadioTowerSpacing = ReadInt(source, "serviceRadioTowerSpacing", ServiceRadioTowerSpacing);
            ServiceUndergroundParkingSpacing = ReadInt(source, "serviceUndergroundParkingSpacing", ServiceUndergroundParkingSpacing);
            if (sanitize)
            {
                Sanitize();
            }
        }

        public static CityMakerConfig Load()
        {
            CityMakerConfig config = new CityMakerConfig();
            string path = ConfigPath;
            try
            {
                if (!File.Exists(path))
                {
                    if (!s_SuppressIssueClear)
                    {
                        LastIssue = "";
                    }
                    config.Save();
                    return config;
                }
                JObject parsed;
                bool recoveredFromBackup = false;
                try
                {
                    parsed = JObject.Parse(File.ReadAllText(path));
                }
                catch (Exception mainError)
                {
                    string backupPath = path + ".bak";
                    if (!File.Exists(backupPath))
                    {
                        throw;
                    }
                    try
                    {
                        parsed = JObject.Parse(File.ReadAllText(backupPath));
                    }
                    catch (Exception backupError)
                    {
                        throw new InvalidDataException(
                            $"config and backup unreadable: {mainError.Message} / {backupError.Message}");
                    }
                    recoveredFromBackup = true;
                    bool healed = AtomicFile.HealFromBackup(path);
                    LastIssue = healed
                        ? "config.json 损坏，已从 .bak 恢复（原文件保留为 .corrupt）"
                        : "config.json 损坏，已从 .bak 读取但写回失败";
                    Mod.Log.Warn("city-maker config recovered from .bak backup healer=" + healed);
                }
                if (!recoveredFromBackup && !s_SuppressIssueClear)
                {
                    LastIssue = "";
                }
                int version = ReadInt(parsed, "version", 0);
                // Run migrations against the raw values first; sanitizing before
                // migration would clamp legacy defaults (e.g. local=125) and
                // prevent the version < 6/7 default-upgrade checks from matching.
                config.Apply(parsed, false);
                if (version < CurrentVersion)
                {
                    if (version < 2)
                    {
                        config.AllowSteepCorridor = true;
                    }
                    if (version < 3)
                    {
                        if (Math.Abs(config.MaxWaterWidth - 180f) < 0.01f)
                        {
                            config.MaxWaterWidth = 300f;
                        }
                        if (Math.Abs(config.EdgeMargin - 125f) < 0.01f)
                        {
                            config.EdgeMargin = 800f;
                        }
                    }
                    if (version < 4 && Math.Abs(config.MaxWaterWidth - 300f) < 0.01f)
                    {
                        config.MaxWaterWidth = 400f;
                    }
                    if (version < 5 && Math.Abs(config.EdgeMargin - 800f) < 0.01f)
                    {
                        config.EdgeMargin = 600f;
                    }
                    if (version < 6 && config.Primary == 500 && config.Secondary == 250 && config.Local == 125)
                    {
                        config.Primary = 1000;
                        config.Secondary = 500;
                        config.Local = 250;
                    }
                    if (version < 7)
                    {
                        if (config.Primary == 1000 && config.Secondary == 500 && config.Local == 250)
                        {
                            config.Primary = 800;
                            config.Secondary = 400;
                            config.Local = 200;
                        }
                        if (Math.Abs(config.ObstacleClearance - 8f) < 0.01f)
                        {
                            config.ObstacleClearance = 20f;
                        }
                        if (Math.Abs(config.RiverBankClearance - 8f) < 0.01f)
                        {
                            config.RiverBankClearance = 20f;
                        }
                    }
                    if (version < 8 && Math.Abs(config.CrossingSpacing - 1000f) < 0.01f)
                    {
                        config.CrossingSpacing = 400f;
                    }
                    if (version < 9)
                    {
                        if (Math.Abs(config.MaxWaterWidth - 400f) < 0.01f)
                        {
                            config.MaxWaterWidth = 600f;
                        }
                        if (Math.Abs(config.WaterDepth - 0.5f) < 0.01f)
                        {
                            config.WaterDepth = 0.3f;
                        }
                        if (Math.Abs(config.MaxTerrainSlope - 0.15f) < 0.01f)
                        {
                            config.MaxTerrainSlope = 0.18f;
                        }
                        if (Math.Abs(config.SampleStep - 25f) < 0.01f)
                        {
                            config.SampleStep = 15f;
                        }
                        if (Math.Abs(config.RiverBankClearance - 20f) < 0.01f)
                        {
                            config.RiverBankClearance = 12f;
                        }
                    }
                    if (version < 10)
                    {
                        if (Math.Abs(config.ObstacleClearance - 20f) < 0.01f)
                        {
                            config.ObstacleClearance = 8f;
                        }
                        if (Math.Abs(config.RiverBankClearance - 12f) < 0.01f)
                        {
                            config.RiverBankClearance = 8f;
                        }
                    }
                    if (version < 11 && Math.Abs(config.CrossingSpacing - 600f) < 0.01f)
                    {
                        config.CrossingSpacing = 400f;
                    }
                    if (version < 14)
                    {
                        if (config.ServiceClinicSpacing == 8000)
                        {
                            config.ServiceClinicSpacing = CityMakerServiceTypes.DefaultClinicSpacing;
                        }
                        if (config.ServiceHospitalSpacing == 16000)
                        {
                            config.ServiceHospitalSpacing = CityMakerServiceTypes.DefaultHospitalSpacing;
                        }
                        if (config.ServiceCrematoriumSpacing == 16000)
                        {
                            config.ServiceCrematoriumSpacing = CityMakerServiceTypes.DefaultCrematoriumSpacing;
                        }
                        if (config.ServiceElementarySchoolSpacing == 10000)
                        {
                            config.ServiceElementarySchoolSpacing = CityMakerServiceTypes.DefaultElementarySchoolSpacing;
                        }
                        if (config.ServiceHighSchoolSpacing == 14000)
                        {
                            config.ServiceHighSchoolSpacing = CityMakerServiceTypes.DefaultHighSchoolSpacing;
                        }
                        if (config.ServiceUniversitySpacing == 24000)
                        {
                            config.ServiceUniversitySpacing = CityMakerServiceTypes.DefaultUniversitySpacing;
                        }
                        if (config.ServiceFireStationSpacing == 12000)
                        {
                            config.ServiceFireStationSpacing = CityMakerServiceTypes.DefaultFireStationSpacing;
                        }
                        if (config.ServicePoliceStationSpacing == 12000)
                        {
                            config.ServicePoliceStationSpacing = CityMakerServiceTypes.DefaultPoliceStationSpacing;
                        }
                        if (config.ServiceParkSpacing == 8000)
                        {
                            config.ServiceParkSpacing = CityMakerServiceTypes.DefaultParkSpacing;
                        }
                        if (config.ServiceRadioTowerSpacing == 16000)
                        {
                            config.ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
                        }
                    }
                    if (version < 15)
                    {
                        if (config.ServiceCrematoriumSpacing == 5000)
                        {
                            config.ServiceCrematoriumSpacing = CityMakerServiceTypes.DefaultCrematoriumSpacing;
                        }
                        if (config.ServiceRadioTowerSpacing == 5000)
                        {
                            config.ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
                        }
                    }
                    if (version < 16)
                    {
                        if (config.ServiceRadioTowerSpacing == 3500)
                        {
                            config.ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
                        }
                    }
                    if (version < 17)
                    {
                        if (config.ServiceFireStationSpacing == 4000)
                        {
                            config.ServiceFireStationSpacing = CityMakerServiceTypes.DefaultFireStationSpacing;
                        }
                        if (config.ServicePoliceStationSpacing == 4000)
                        {
                            config.ServicePoliceStationSpacing = CityMakerServiceTypes.DefaultPoliceStationSpacing;
                        }
                        if (config.ServiceRadioTowerSpacing == 2500)
                        {
                            config.ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
                        }
                    }
                    if (version < 18)
                    {
                        if (config.ServiceClinicSpacing == 3000)
                        {
                            config.ServiceClinicSpacing = CityMakerServiceTypes.DefaultClinicSpacing;
                        }
                        if (config.ServiceCrematoriumSpacing == 3500)
                        {
                            config.ServiceCrematoriumSpacing = CityMakerServiceTypes.DefaultCrematoriumSpacing;
                        }
                        if (config.ServiceElementarySchoolSpacing == 3500)
                        {
                            config.ServiceElementarySchoolSpacing = CityMakerServiceTypes.DefaultElementarySchoolSpacing;
                        }
                        if (config.ServiceFireStationSpacing == 3500)
                        {
                            config.ServiceFireStationSpacing = CityMakerServiceTypes.DefaultFireStationSpacing;
                        }
                        if (config.ServicePoliceStationSpacing == 3500)
                        {
                            config.ServicePoliceStationSpacing = CityMakerServiceTypes.DefaultPoliceStationSpacing;
                        }
                        if (config.ServiceParkSpacing == 2500)
                        {
                            config.ServiceParkSpacing = CityMakerServiceTypes.DefaultParkSpacing;
                        }
                        if (config.ServiceRadioTowerSpacing == 3500)
                        {
                            config.ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
                        }
                    }
                    if (version < 19)
                    {
                        if (config.ServiceParkSpacing == 2000)
                        {
                            config.ServiceParkSpacing = CityMakerServiceTypes.DefaultParkSpacing;
                        }
                    }
                }
                bool sanitized = config.Sanitize();
                if (version < CurrentVersion || recoveredFromBackup || sanitized)
                {
                    config.Save();
                }
            }
            catch (Exception e)
            {
                string corruptPath = QuarantineFile(path);
                LastIssue = corruptPath != null
                    ? $"config.json 读取失败，已隔离为 {Path.GetFileName(corruptPath)} 并恢复默认值：{e.Message}"
                    : $"config.json 读取失败，已使用默认值：{e.Message}";
                config.Save();
                Mod.Log.Warn(
                    $"city-maker config load failed: {e.GetType().Name}: {e.Message}; quarantined={corruptPath}");
            }
            return config;
        }

        private static string QuarantineFile(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return null;
                }
                string corrupt = path + ".corrupt";
                if (File.Exists(corrupt))
                {
                    corrupt = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
                    int suffix = 1;
                    while (File.Exists(corrupt))
                    {
                        corrupt = path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + suffix++;
                    }
                }
                try
                {
                    File.Move(path, corrupt);
                    return corrupt;
                }
                catch
                {
                    try
                    {
                        File.Copy(path, corrupt, true);
                        return corrupt;
                    }
                    catch
                    {
                        return null;
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public void Save()
        {
            try
            {
                string path = ConfigPath;
                AtomicFile.WriteAllText(path, ToJObject().ToString(Newtonsoft.Json.Formatting.Indented));
                if (!string.IsNullOrEmpty(LastIssue)
                    && LastIssue.StartsWith("config.json 保存失败", StringComparison.Ordinal))
                {
                    LastIssue = "";
                }
            }
            catch (Exception e)
            {
                LastIssue = $"config.json 保存失败：{e.GetType().Name}: {e.Message}";
                Mod.Log.Warn($"city-maker config save failed: {e.GetType().Name}: {e.Message}");
            }
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static float Clamp(float value, float min, float max, float fallback)
        {
            if (!IsFinite(value))
            {
                return fallback;
            }
            return Math.Max(min, Math.Min(max, value));
        }

        private static int ReadInt(JObject source, string key, int fallback)
        {
            JToken token = source[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }
            try
            {
                return token.Value<int>();
            }
            catch
            {
                return fallback;
            }
        }

        private static float ReadFloat(JObject source, string key, float fallback)
        {
            JToken token = source[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }
            try
            {
                return token.Value<float>();
            }
            catch
            {
                return fallback;
            }
        }

        private static bool ReadBool(JObject source, string key, bool fallback)
        {
            JToken token = source[key];
            if (token == null || token.Type == JTokenType.Null)
            {
                return fallback;
            }
            try
            {
                return token.Value<bool>();
            }
            catch
            {
                return fallback;
            }
        }
    }
}
