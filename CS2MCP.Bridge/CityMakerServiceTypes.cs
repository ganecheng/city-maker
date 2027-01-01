using System;
using System.Collections.Generic;

namespace CS2MCP
{
    /// <summary>
    /// Fixed list of public service buildings city-maker may place in phase 2.
    /// Anything not listed here is never built automatically.
    /// </summary>
    internal static class CityMakerServiceTypes
    {
        internal sealed class ServiceType
        {
            public string Prefab;
            public string Label;

            public ServiceType(string prefab, string label)
            {
                Prefab = prefab;
                Label = label;
            }
        }

        public static readonly ServiceType[] All =
        {
            new ServiceType("MedicalClinic01", "诊所"),
            new ServiceType("Hospital01", "医院"),
            new ServiceType("Crematorium01", "火葬场"),
            new ServiceType("ElementarySchool01", "小学"),
            new ServiceType("HighSchool01", "中学"),
            new ServiceType("University01", "大学"),
            new ServiceType("FireStation01", "消防站"),
            new ServiceType("PoliceStation01", "警察局"),
            new ServiceType("CityPark01", "公园"),
            new ServiceType("RadioMast01", "无线电塔"),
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
