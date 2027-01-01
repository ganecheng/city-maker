using Colossal.UI.Binding;
using Game.UI;
using UnityEngine.Scripting;

namespace CS2MCP
{
    /// <summary>
    /// city-maker in-game UI bindings: panelState is a lightweight JSON snapshot
    /// of the build controller; start/stop triggers drive CityMakerBuildSystem.
    /// The snapshot is pushed immediately on state transitions and throttled
    /// while a job is active; it excludes the heavy plan object used by the API.
    /// </summary>
    public sealed class CityMakerUISystem : UISystemBase
    {
        private const string Group = "CityMaker";
        private const int PushIntervalFrames = 6;

        private ValueBinding<string> m_PanelState;
        private CityMakerBuildSystem m_Builder;
        private string m_LastState = "";
        private int m_Frame;
        private int m_LastPushedRevision = -1;
        private int m_LastPushFrame;

        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            m_Builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            string initial = m_Builder.PanelStateJson();
            m_LastState = initial;
            m_LastPushedRevision = m_Builder.StatusRevision;
            m_PanelState = new ValueBinding<string>(Group, "panelState", initial, ValueWriters.Create<string>());
            AddBinding(m_PanelState);
            AddBinding(new TriggerBinding<string>(Group, "start", OnStart, ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(Group, "stop", OnStop, ValueReaders.Create<string>()));
            AddBinding(new TriggerBinding<string>(Group, "clearLedgerDirty", OnClearLedgerDirty, ValueReaders.Create<string>()));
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

        private void OnClearLedgerDirty(string _)
        {
            m_Builder.ClearLedgerDirtyFlag(out string __);
            PushState();
        }

        private void PushState()
        {
            m_LastPushedRevision = m_Builder.StatusRevision;
            m_LastPushFrame = m_Frame;
            string state = m_Builder.PanelStateJson();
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
            m_Frame++;
            int revision = m_Builder.StatusRevision;
            bool busy = m_Builder.IsBusy;
            bool revisionChanged = revision != m_LastPushedRevision;
            bool intervalElapsed = m_Frame - m_LastPushFrame >= PushIntervalFrames;
            if ((!busy && revisionChanged) || (busy && intervalElapsed))
            {
                PushState();
            }
        }
    }
}
