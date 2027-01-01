using System;
using System.Collections.Generic;

namespace CS2MCP
{
    /// <summary>
    /// Fixed list of public service buildings city-maker may place in phase 2.
    /// Anything not listed here is never built automatically. Each type carries
    /// its own config key and default placement interval along surface roads.
    /// </summary>
    internal static class CityMakerServiceTypes
    {
        public const int DefaultClinicSpacing = 2000;
        public const int DefaultHospitalSpacing = 6000;
        public const int DefaultCrematoriumSpacing = 2000;
        public const int DefaultElementarySchoolSpacing = 2000;
        public const int DefaultHighSchoolSpacing = 6000;
        public const int DefaultUniversitySpacing = 10000;
        public const int DefaultFireStationSpacing = 2000;
        public const int DefaultPoliceStationSpacing = 2000;
        public const int DefaultParkSpacing = 1000;
        public const int DefaultRadioTowerSpacing = 2000;
        public const int DefaultUndergroundParkingSpacing = 300;

        internal sealed class ServiceType
        {
            public string Prefab;
            public string Label;
            public string ConfigKey;
            public int DefaultSpacing;

            public ServiceType(string prefab, string label, string configKey, int defaultSpacing)
            {
                Prefab = prefab;
                Label = label;
                ConfigKey = configKey;
                DefaultSpacing = defaultSpacing;
            }
        }

        public static readonly ServiceType[] All =
        {
            new ServiceType("MedicalClinic01", "诊所", "serviceClinicSpacing", DefaultClinicSpacing),
            new ServiceType("Hospital01", "医院", "serviceHospitalSpacing", DefaultHospitalSpacing),
            new ServiceType("Crematorium01", "火葬场", "serviceCrematoriumSpacing", DefaultCrematoriumSpacing),
            new ServiceType("ElementarySchool01", "小学", "serviceElementarySchoolSpacing", DefaultElementarySchoolSpacing),
            new ServiceType("HighSchool01", "中学", "serviceHighSchoolSpacing", DefaultHighSchoolSpacing),
            new ServiceType("University01", "大学", "serviceUniversitySpacing", DefaultUniversitySpacing),
            new ServiceType("FireStation01", "消防站", "serviceFireStationSpacing", DefaultFireStationSpacing),
            new ServiceType("PoliceStation01", "警察局", "servicePoliceStationSpacing", DefaultPoliceStationSpacing),
            new ServiceType("CityPark01", "公园", "serviceParkSpacing", DefaultParkSpacing),
            new ServiceType("TelecomTower01", "广播电视塔", "serviceRadioTowerSpacing", DefaultRadioTowerSpacing),
            new ServiceType("ParkingHall02", "地下停车场", "serviceUndergroundParkingSpacing", DefaultUndergroundParkingSpacing),
        };

        public static readonly HashSet<string> PrefabNames = BuildPrefabSet();

        private static HashSet<string> BuildPrefabSet()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ServiceType type in All)
            {
                set.Add(type.Prefab);
            }
            return set;
        }
    }
}
