using System;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;

namespace CS2MCP
{
    public sealed class Mod : IMod
    {
        public const string Name = "city-maker";
        public const string Version = "0.1.0";

        public static readonly ILog Log = LogManager.GetLogger(Name).SetShowsErrorsInUI(false);
        private CityMakerSettings m_Settings;

        public void OnLoad(UpdateSystem updateSystem)
        {
            CityMakerConfig.SetIssueClearSuppressed(true);
            try
            {
                m_Settings = new CityMakerSettings(this);
                m_Settings.RegisterLocales();
                CityMakerSettings defaults = m_Settings.Clone();
                m_Settings.RegisterInOptionsUI();
                AssetDatabase.global.LoadSettings(Name, m_Settings, defaults);
                m_Settings.SyncFromConfig(CityMakerConfig.Load());
                m_Settings.ApplyAndSave();
            }
            catch (Exception e)
            {
                Log.Warn($"city-maker settings registration failed: {e.GetType().Name}: {e.Message}");
            }
            finally
            {
                CityMakerConfig.SetIssueClearSuppressed(false);
            }

            Log.Info($"{Name} {Version} loading, registering bridge systems");
            updateSystem.UpdateAt<BridgeSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<BridgeToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<BridgeTransitToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<BridgeTransitRenameSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<BridgeMapTileRefreshSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<BridgeRoadToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<BridgeAreaToolSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<BridgeGridBuilderSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<BridgeToolWatchdogSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<CityMakerCheatSystem>(SystemUpdatePhase.UIUpdate);
            updateSystem.UpdateAt<CityMakerBuildSystem>(SystemUpdatePhase.ToolUpdate);
            updateSystem.UpdateAt<CityMakerUISystem>(SystemUpdatePhase.UIUpdate);
        }

        public void OnDispose()
        {
            Log.Info($"{Name} disposing");
            BridgeSystem.Instance?.StopServer();
        }
    }
}
