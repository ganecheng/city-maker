using System;
using System.Collections.Generic;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.City;
using Game.Common;
using Game.Prefabs;
using Game.SceneFlow;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// city-maker: when a city is loaded or created, automatically unlock all
    /// locked prefabs and milestones, unlock every map tile, and keep the city
    /// treasury topped up (unlimited money). Always on, per the agreed usage
    /// mode ("无限资金，解锁全部").
    /// </summary>
    public sealed class CityMakerCheatSystem : GameSystemBase
    {
        private const int MoneyCheckInterval = 120;

        private EntityQuery m_LockedPrefabQuery;
        private EntityQuery m_LockedTileQuery;
        private CitySystem m_CitySystem;
        private Entity m_AppliedCity = Entity.Null;
        private bool m_Applied;
        private int m_RetryFrames;
        private int m_MoneyCheckCountdown;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_CitySystem = World.GetOrCreateSystemManaged<CitySystem>();
            m_LockedPrefabQuery = GetEntityQuery(
                ComponentType.ReadOnly<Game.Prefabs.Locked>(),
                ComponentType.Exclude<Game.Prefabs.MilestoneData>());
            m_LockedTileQuery = GetEntityQuery(
                ComponentType.ReadOnly<MapTile>(),
                ComponentType.ReadOnly<Native>());
        }

        [Preserve]
        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_AppliedCity = Entity.Null;
            m_Applied = false;
            m_RetryFrames = 0;
        }

        [Preserve]
        protected override void OnUpdate()
        {
            GameManager manager = GameManager.instance;
            if (manager == null || manager.gameMode != GameMode.Game)
            {
                m_AppliedCity = Entity.Null;
                m_Applied = false;
                m_RetryFrames = 0;
                return;
            }
            Entity city = m_CitySystem != null ? m_CitySystem.City : Entity.Null;
            if (city == Entity.Null || !EntityManager.Exists(city))
            {
                return;
            }
            if (city != m_AppliedCity)
            {
                m_AppliedCity = city;
                m_Applied = false;
                m_RetryFrames = 0;
            }
            if (!m_Applied)
            {
                try
                {
                    ApplyCheats(city);
                    m_Applied = true;
                    m_RetryFrames = 0;
                    m_MoneyCheckCountdown = MoneyCheckInterval;
                }
                catch (Exception e)
                {
                    m_RetryFrames++;
                    if (m_RetryFrames == 1 || m_RetryFrames % 120 == 0)
                    {
                        Mod.Log.Warn($"auto cheats not applied yet (try {m_RetryFrames}): {e.GetType().Name}: {e.Message}");
                    }
                }
                return;
            }
            if (--m_MoneyCheckCountdown <= 0)
            {
                m_MoneyCheckCountdown = MoneyCheckInterval;
                TopUpMoney(city);
            }
        }

        private void ApplyCheats(Entity city)
        {
            EntityManager em = EntityManager;
            int unlockedPrefabs = 0;
            using (NativeArray<Entity> prefabs = m_LockedPrefabQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < prefabs.Length; i++)
                {
                    Entity prefab = prefabs[i];
                    if (em.HasComponent<Game.Prefabs.Locked>(prefab) && em.IsComponentEnabled<Game.Prefabs.Locked>(prefab))
                    {
                        em.SetComponentEnabled<Game.Prefabs.Locked>(prefab, false);
                        unlockedPrefabs++;
                    }
                }
            }

            MilestoneSystem milestone = World.GetOrCreateSystemManaged<MilestoneSystem>();
            milestone.UnlockAllMilestones();

            var lockedTiles = new List<Entity>();
            using (NativeArray<Entity> tiles = m_LockedTileQuery.ToEntityArray(Allocator.Temp))
            {
                for (int i = 0; i < tiles.Length; i++)
                {
                    lockedTiles.Add(tiles[i]);
                }
            }
            if (lockedTiles.Count > 0)
            {
                MapTilePurchaseSystem purchase = World.GetOrCreateSystemManaged<MapTilePurchaseSystem>();
                purchase.UnlockMapTiles();
                // UnlockMapTiles flags Updated in the UI phase; re-flag in ToolUpdate so the border redraws.
                World.GetOrCreateSystemManaged<BridgeMapTileRefreshSystem>().Enqueue(lockedTiles);
            }

            PlayerMoney money = em.GetComponentData<PlayerMoney>(city);
            int moneyBefore = money.money;
            if (!money.m_Unlimited)
            {
                money.m_Unlimited = true;
                em.SetComponentData(city, money);
            }
            Mod.Log.Info($"auto cheats applied: {unlockedPrefabs} prefabs unlocked, milestones unlocked, {lockedTiles.Count} map tiles unlocked, money {moneyBefore} -> unlimited={em.GetComponentData<PlayerMoney>(city).m_Unlimited}");
        }

        private void TopUpMoney(Entity city)
        {
            if (!EntityManager.HasComponent<PlayerMoney>(city))
            {
                return;
            }
            PlayerMoney money = EntityManager.GetComponentData<PlayerMoney>(city);
            if (!money.m_Unlimited)
            {
                money.m_Unlimited = true;
                EntityManager.SetComponentData(city, money);
            }
        }
    }
}
