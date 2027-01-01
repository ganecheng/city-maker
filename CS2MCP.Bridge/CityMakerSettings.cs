using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Colossal.IO.AssetDatabase;
using Colossal.Localization;
using Game.Modding;
using Game.SceneFlow;
using Game.Settings;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    /// <summary>
    /// CityMaker 参数设置（游戏 Options 菜单原生页面）。
    /// 属性变更后通过 Apply 写回 ModsData/CityMaker/config.json，规划器 / HTTP 接口继续读取该文件。
    /// </summary>
    [FileLocation("ModsSettings/CityMaker/CityMaker")]
    [SettingsUIGroupOrder(GroupRoads, GroupTunnel, GroupWater, GroupServices, GroupActions)]
    [SettingsUIShowGroupName(GroupRoads, GroupTunnel, GroupWater, GroupServices, GroupActions)]
    public sealed class CityMakerSettings : ModSetting
    {
        private const string GroupRoads = "GroupRoads";
        private const string GroupTunnel = "GroupTunnel";
        private const string GroupWater = "GroupWater";
        private const string GroupServices = "GroupServices";
        private const string GroupActions = "GroupActions";
        private const string LocaleResourcePrefix = "CityMaker.Locales.";

        public CityMakerSettings(IMod mod) : base(mod)
        {
            SetDefaults();
        }

        public override void SetDefaults()
        {
            Primary = 800;
            Secondary = 400;
            Local = 200;
            MaxTerrainSlopePercent = 18;
            JunctionClearance = 44;
            EdgeMargin = 600;
            BuildingClearance = 2;
            AvoidBuildings = true;
            CrossingSpacing = 400;
            ObstacleClearance = 8;
            RiverBankClearance = 8;
            MaxWaterWidth = 600;
            WaterDepthCm = 30;
            SampleStep = 15;
            AllowSteepCorridor = true;
            ServiceClinicSpacing = CityMakerServiceTypes.DefaultClinicSpacing;
            ServiceHospitalSpacing = CityMakerServiceTypes.DefaultHospitalSpacing;
            ServiceCrematoriumSpacing = CityMakerServiceTypes.DefaultCrematoriumSpacing;
            ServiceElementarySchoolSpacing = CityMakerServiceTypes.DefaultElementarySchoolSpacing;
            ServiceHighSchoolSpacing = CityMakerServiceTypes.DefaultHighSchoolSpacing;
            ServiceUniversitySpacing = CityMakerServiceTypes.DefaultUniversitySpacing;
            ServiceFireStationSpacing = CityMakerServiceTypes.DefaultFireStationSpacing;
            ServicePoliceStationSpacing = CityMakerServiceTypes.DefaultPoliceStationSpacing;
            ServiceParkSpacing = CityMakerServiceTypes.DefaultParkSpacing;
            ServiceRadioTowerSpacing = CityMakerServiceTypes.DefaultRadioTowerSpacing;
            ServiceUndergroundParkingSpacing = CityMakerServiceTypes.DefaultUndergroundParkingSpacing;
        }

        [SettingsUISection(GroupRoads)]
        [SettingsUISlider(min = CityPlanLimits.MinPrimarySpacing, max = CityPlanLimits.MaxPrimarySpacing, step = 50f)]
        public int Primary { get; set; }

        [SettingsUISection(GroupRoads)]
        [SettingsUISlider(min = CityPlanLimits.MinSecondarySpacing, max = CityPlanLimits.MaxSecondarySpacing, step = 25f)]
        public int Secondary { get; set; }

        [SettingsUISection(GroupRoads)]
        [SettingsUISlider(min = CityPlanLimits.MinLocalSpacing, max = CityPlanLimits.MaxLocalSpacing, step = 25f)]
        public int Local { get; set; }

        [SettingsUISection(GroupRoads)]
        [SettingsUISlider(min = CityPlanLimits.MinJunctionClearance, max = CityPlanLimits.MaxJunctionClearance, step = 2f)]
        public int JunctionClearance { get; set; }

        [SettingsUISection(GroupRoads)]
        [SettingsUISlider(min = CityPlanLimits.MinEdgeMargin, max = CityPlanLimits.MaxEdgeMargin, step = 25f)]
        public int EdgeMargin { get; set; }

        [SettingsUISection(GroupRoads)]
        [SettingsUISlider(min = CityPlanLimits.MinBuildingClearance, max = CityPlanLimits.MaxBuildingClearance, step = 1f)]
        public int BuildingClearance { get; set; }

        [SettingsUISection(GroupRoads)]
        public bool AvoidBuildings { get; set; }

        [SettingsUISection(GroupTunnel)]
        [SettingsUISlider(min = CityPlanLimits.MinTerrainSlopePercent, max = CityPlanLimits.MaxTerrainSlopePercent, step = 1f)]
        public int MaxTerrainSlopePercent { get; set; }

        [SettingsUISection(GroupTunnel)]
        [SettingsUISlider(min = CityPlanLimits.MinCrossingSpacing, max = CityPlanLimits.MaxCrossingSpacing, step = 50f)]
        public int CrossingSpacing { get; set; }

        [SettingsUISection(GroupTunnel)]
        [SettingsUISlider(min = CityPlanLimits.MinObstacleClearance, max = CityPlanLimits.MaxObstacleClearance, step = 1f)]
        public int ObstacleClearance { get; set; }

        [SettingsUISection(GroupTunnel)]
        [SettingsUISlider(min = CityPlanLimits.MinRiverBankClearance, max = CityPlanLimits.MaxRiverBankClearance, step = 1f)]
        public int RiverBankClearance { get; set; }

        [SettingsUISection(GroupTunnel)]
        public bool AllowSteepCorridor { get; set; }

        [SettingsUISection(GroupWater)]
        [SettingsUISlider(min = CityPlanLimits.MinMaxWaterWidth, max = CityPlanLimits.MaxMaxWaterWidth, step = 20f)]
        public int MaxWaterWidth { get; set; }

        [SettingsUISection(GroupWater)]
        [SettingsUISlider(min = CityPlanLimits.MinWaterDepthCm, max = CityPlanLimits.MaxWaterDepthCm, step = 5f)]
        public int WaterDepthCm { get; set; }

        [SettingsUISection(GroupWater)]
        [SettingsUISlider(min = CityPlanLimits.MinSampleStep, max = CityPlanLimits.MaxSampleStep, step = 5f)]
        public int SampleStep { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceClinicSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceHospitalSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceCrematoriumSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceElementarySchoolSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceHighSchoolSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceUniversitySpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceFireStationSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServicePoliceStationSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceParkSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceRadioTowerSpacing { get; set; }

        [SettingsUISection(GroupServices)]
        [SettingsUISlider(min = CityPlanLimits.MinServiceSpacing, max = CityPlanLimits.MaxServiceSpacing, step = 100f)]
        public int ServiceUndergroundParkingSpacing { get; set; }

        [SettingsUIButton]
        [SettingsUIConfirmation]
        [SettingsUISection(GroupActions)]
        public bool ResetSettings
        {
            set
            {
                SetDefaults();
                ApplyAndSave();
            }
        }

        internal CityMakerSettings Clone()
        {
            return (CityMakerSettings)MemberwiseClone();
        }

        public void SyncFromConfig(CityMakerConfig config)
        {
            if (config == null)
            {
                return;
            }
            Primary = config.Primary;
            Secondary = config.Secondary;
            Local = config.Local;
            MaxTerrainSlopePercent = (int)Math.Round(config.MaxTerrainSlope * 100f);
            JunctionClearance = (int)Math.Round(config.JunctionClearance);
            EdgeMargin = (int)Math.Round(config.EdgeMargin);
            BuildingClearance = (int)Math.Round(config.BuildingClearance);
            AvoidBuildings = config.AvoidBuildings;
            CrossingSpacing = (int)Math.Round(config.CrossingSpacing);
            ObstacleClearance = (int)Math.Round(config.ObstacleClearance);
            RiverBankClearance = (int)Math.Round(config.RiverBankClearance);
            MaxWaterWidth = (int)Math.Round(config.MaxWaterWidth);
            WaterDepthCm = (int)Math.Round(config.WaterDepth * 100f);
            SampleStep = (int)Math.Round(config.SampleStep);
            AllowSteepCorridor = config.AllowSteepCorridor;
            ServiceClinicSpacing = config.ServiceClinicSpacing;
            ServiceHospitalSpacing = config.ServiceHospitalSpacing;
            ServiceCrematoriumSpacing = config.ServiceCrematoriumSpacing;
            ServiceElementarySchoolSpacing = config.ServiceElementarySchoolSpacing;
            ServiceHighSchoolSpacing = config.ServiceHighSchoolSpacing;
            ServiceUniversitySpacing = config.ServiceUniversitySpacing;
            ServiceFireStationSpacing = config.ServiceFireStationSpacing;
            ServicePoliceStationSpacing = config.ServicePoliceStationSpacing;
            ServiceParkSpacing = config.ServiceParkSpacing;
            ServiceRadioTowerSpacing = config.ServiceRadioTowerSpacing;
            ServiceUndergroundParkingSpacing = config.ServiceUndergroundParkingSpacing;
        }

        private void CopyToConfig(CityMakerConfig config)
        {
            config.Primary = Primary;
            config.Secondary = Secondary;
            config.Local = Local;
            config.MaxTerrainSlope = MaxTerrainSlopePercent / 100f;
            config.JunctionClearance = JunctionClearance;
            config.EdgeMargin = EdgeMargin;
            config.BuildingClearance = BuildingClearance;
            config.AvoidBuildings = AvoidBuildings;
            config.CrossingSpacing = CrossingSpacing;
            config.ObstacleClearance = ObstacleClearance;
            config.RiverBankClearance = RiverBankClearance;
            config.MaxWaterWidth = MaxWaterWidth;
            config.WaterDepth = WaterDepthCm / 100f;
            config.SampleStep = SampleStep;
            config.AllowSteepCorridor = AllowSteepCorridor;
            config.ServiceClinicSpacing = ServiceClinicSpacing;
            config.ServiceHospitalSpacing = ServiceHospitalSpacing;
            config.ServiceCrematoriumSpacing = ServiceCrematoriumSpacing;
            config.ServiceElementarySchoolSpacing = ServiceElementarySchoolSpacing;
            config.ServiceHighSchoolSpacing = ServiceHighSchoolSpacing;
            config.ServiceUniversitySpacing = ServiceUniversitySpacing;
            config.ServiceFireStationSpacing = ServiceFireStationSpacing;
            config.ServicePoliceStationSpacing = ServicePoliceStationSpacing;
            config.ServiceParkSpacing = ServiceParkSpacing;
            config.ServiceRadioTowerSpacing = ServiceRadioTowerSpacing;
            config.ServiceUndergroundParkingSpacing = ServiceUndergroundParkingSpacing;
        }

        public override void Apply()
        {
            CityMakerConfig config = CityMakerConfig.Load();
            CopyToConfig(config);
            config.Sanitize();
            config.Save();
            SyncFromConfig(config);
            base.Apply();
        }

        public void RegisterLocales()
        {
            try
            {
                LocalizationManager manager = GameManager.instance?.localizationManager;
                if (manager == null)
                {
                    return;
                }
                RegisterLocale(manager, "en-US");
                RegisterLocale(manager, "zh-HANS");
            }
            catch (Exception e)
            {
                Mod.Log.Warn($"city-maker locale registration failed: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void RegisterLocale(LocalizationManager manager, string localeId)
        {
            string resourceName = LocaleResourcePrefix + localeId + ".json";
            Assembly assembly = typeof(CityMakerSettings).Assembly;
            using (Stream stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    return;
                }
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    JObject parsed = JObject.Parse(reader.ReadToEnd());
                    var entries = new Dictionary<string, string>();
                    foreach (JProperty property in parsed.Properties())
                    {
                        entries[property.Name] = property.Value.ToString();
                    }
                    manager.AddSource(localeId, new MemorySource(entries));
                }
            }
        }
    }
}
