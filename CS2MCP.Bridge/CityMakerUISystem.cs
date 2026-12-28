using Colossal.UI.Binding;
using Game.UI;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// CityMaker in-game UI bindings: panelState is a JSON snapshot of the whole
    /// build controller; start/stop/regenerate triggers drive CityMakerBuildSystem.
    /// </summary>
    public sealed class CityMakerUISystem : UISystemBase
    {
        private const string Group = "CityMaker";

        private ValueBinding<string> m_PanelState;
        private CityMakerBuildSystem m_Builder;
        private string m_LastState = "";

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            m_PanelState = new ValueBinding<string>(Group, "panelState", m_Builder.StatusJson(), ValueWriters.Create<string>());
            AddBinding(m_PanelState);
            AddBinding(new TriggerBinding<string>(Group, "start", OnStart, ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(Group, "stop", OnStop, ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(Group, "regenerate", OnRegenerate, ValueReaders.Create<string>()));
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

        private void OnRegenerate(string query)
        {
            m_Builder.Regenerate(query ?? "", out string _);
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
        }
    }
}
