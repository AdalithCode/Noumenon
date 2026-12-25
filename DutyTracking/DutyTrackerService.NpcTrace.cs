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

    private void StartNpcTrace(IAgentLifecycle? lifecycle)
    {
        agents = lifecycle;
        if (agents == null) return;
        AgentId[] menus = [AgentId.Dawn, AgentId.DawnStory];
        agents.RegisterListener(AgentEvent.PreReceiveEvent, menus, OnNpcEvent);
        agents.RegisterListener(AgentEvent.PreReceiveEventWithResult, menus, OnNpcEvent);
    }

    private unsafe void OnNpcEvent(AgentEvent type, AgentArgs args)
    {
        if (args is not AgentReceiveEventArgs evt) return;
        var trust = args.AgentId == AgentId.Dawn;
        var menu = trust ? "Trust" : "Duty Support";
        var agent = (AgentDawnInterface*)args.Agent.Address;
        if (agent == null) return;
        var choice = agent->SelectedContentId;
        var values = (AtkValue*)evt.AtkValues;
        var action = evt.ValueCount > 0 && values != null &&
            values[0].Type is AtkValueType.Int or AtkValueType.UInt ? values[0].Int : -1;
        var duty = dataManager.GetExcelSheet<DawnContent>().GetRowOrDefault(choice)?.Content.RowId;
        log.Information($"NPC trace | {menu} | selection {choice} duty {duty} | {type} kind {evt.EventKind} action {action}");
    }
}
