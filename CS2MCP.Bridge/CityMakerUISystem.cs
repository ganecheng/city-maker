using System;
using System.IO;
using Colossal.UI.Binding;
using Game.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// CityMaker in-game UI bindings: panelState is a JSON snapshot of the whole
    /// build controller; start/stop triggers drive CityMakerBuildSystem;
    /// configState/setConfig expose the shared config.json planner defaults.
    /// </summary>
    public sealed class CityMakerUISystem : UISystemBase
    {
        private const string Group = "CityMaker";

        private ValueBinding<string> m_PanelState;
        private ValueBinding<string> m_ConfigState;
        private CityMakerBuildSystem m_Builder;
        private string m_LastState = "";
        private string m_LastConfigState = "";
        private long m_LastConfigWriteTicks;
        private float m_NextConfigCheck;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            m_PanelState = new ValueBinding<string>(Group, "panelState", m_Builder.StatusJson(), ValueWriters.Create<string>());
            AddBinding(m_PanelState);
            CityMakerConfig config = CityMakerConfig.Load();
            string configJson = config.ToJObject().ToString(Formatting.None);
            m_LastConfigState = configJson;
            m_ConfigState = new ValueBinding<string>(Group, "configState", configJson, ValueWriters.Create<string>());
            AddBinding(m_ConfigState);
            RecordConfigStamp();
            AddBinding(new TriggerBinding<string>(Group, "start", OnStart, ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(Group, "stop", OnStop, ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(Group, "setConfig", OnSetConfig, ValueReaders.Create<string>()));
        }

        private void RecordConfigStamp()
        {
            try
            {
                string path = CityMakerConfig.ConfigPath;
                m_LastConfigWriteTicks = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            }
            catch
            {
                m_LastConfigWriteTicks = 0;
            }
        }

        private void PushConfig(CityMakerConfig config, bool force)
        {
            string json = config.ToJObject().ToString(Formatting.None);
            if (force || json != m_LastConfigState)
            {
                m_LastConfigState = json;
                m_ConfigState.Update(json);
            }
        }

        private void OnSetConfig(string payload)
        {
            CityMakerConfig config = CityMakerConfig.Load();
            if (!string.IsNullOrWhiteSpace(payload))
            {
                try
                {
                    config.Apply(JObject.Parse(payload));
                }
                catch (Exception e)
                {
                    Mod.Log.Warn($"CityMaker setConfig parse failed: {e.GetType().Name}: {e.Message}");
                    return;
                }
            }
            config.Sanitize();
            config.Save();
            RecordConfigStamp();
            PushConfig(config, true);
            PushState();
        }

        private void OnStart(string query)
        {
            m_Builder.Start(query ?? "", out string _);
            PushState();
        }

        private void OnStop(string _)
        {
            m_Builder.Stop(out string __);
            PushState();
        }

        private void PushState()
        {
            string state = m_Builder.StatusJson();
            if (state != m_LastState)
            {
                m_LastState = state;
                m_PanelState.Update(state);
            }
        }

        [Preserve]
        protected override void OnUpdate()
        {
            base.OnUpdate();
            PushState();
            if (UnityEngine.Time.realtimeSinceStartup >= m_NextConfigCheck)
            {
                m_NextConfigCheck = UnityEngine.Time.realtimeSinceStartup + 1f;
                try
                {
                    string path = CityMakerConfig.ConfigPath;
                    long ticks = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
                    if (ticks != m_LastConfigWriteTicks)
                    {
                        m_LastConfigWriteTicks = ticks;
                        if (File.Exists(path))
                        {
                            PushConfig(CityMakerConfig.Load(), false);
                        }
                    }
                }
                catch
                {
                    // ignore transient IO errors while the file is being rewritten
                }
            }
        }
    }
}
