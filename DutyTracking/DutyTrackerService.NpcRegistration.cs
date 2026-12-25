using Dalamud.Game.Agent;
using Dalamud.Game.Agent.AgentArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using AgentId = Dalamud.Game.Agent.AgentId;

namespace Noumenon.DutyTracking;

public partial class DutyTrackerService
{
    private IAgentLifecycle? agents;

    private void WatchNpcRegistration(IAgentLifecycle? lifecycle)
    {
        agents = lifecycle;
        if (agents == null) return;
        AgentId[] menus = [AgentId.Dawn, AgentId.DawnStory];
        agents.RegisterListener(AgentEvent.PreReceiveEvent, menus, OnNpcEvent);
    }

    private NpcRegistration? npcRegistration;

    private readonly record struct NpcRegistration(uint DutyId, bool Trust, long RegisteredAt)
    {
        public bool? Match(uint? dutyId, long now) =>
            DutyId == dutyId && now - RegisteredAt is >= 0 and < 120_000 ? Trust : null;
    }

    private unsafe void OnNpcEvent(AgentEvent type, AgentArgs args)
    {
        if (args is not AgentReceiveEventArgs evt || evt.EventKind != 1 || evt.ValueCount == 0) return;
        var values = (AtkValue*)evt.AtkValues;
        if (values == null || values[0].Type is not (AtkValueType.Int or AtkValueType.UInt)) return;

        // Both menus send action 14 before zoning, followed by -2 as the menu closes.
        if (values[0].Int == -2) return;
        npcRegistration = null;
        if (values[0].Int != 14 || !config.RecordNpcDuties) return;
        var agent = (AgentDawnInterface*)args.Agent.Address;
        if (agent == null) return;
        var duty = dataManager.GetExcelSheet<DawnContent>().GetRowOrDefault(agent->SelectedContentId)?.Content.RowId;
        if (duty is > 0)
            npcRegistration = new(duty.Value, args.AgentId == AgentId.Dawn, Environment.TickCount64);
    }

    private void ConfirmNpcMode(DutyRecord run)
    {
        run.HasNpcHelpers = true;
        if (currentStartedThisSession)
            run.IsTrust = npcRegistration?.Match(run.ContentFinderConditionId, Environment.TickCount64);
        npcRegistration = null;
    }
}
