using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Pearlbook.Research;
using Pearlbook.Windows;

namespace Pearlbook;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/pearlbook";

    private readonly WindowSystem windowSystem = new("Pearlbook");
    private readonly FriendListRecorder recorder;
    private readonly ResearchWindow researchWindow;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Service>();

        recorder = new FriendListRecorder();
        researchWindow = new ResearchWindow(recorder);
        windowSystem.AddWindow(researchWindow);

        pluginInterface.UiBuilder.Draw += windowSystem.Draw;
        pluginInterface.UiBuilder.OpenMainUi += researchWindow.Toggle;
        pluginInterface.UiBuilder.OpenConfigUi += researchWindow.Toggle;

        Service.CommandManager.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Open the Pearlbook research window.",
        });
    }

    public void Dispose()
    {
        Service.CommandManager.RemoveHandler(Command);
        Service.PluginInterface.UiBuilder.Draw -= windowSystem.Draw;
        Service.PluginInterface.UiBuilder.OpenMainUi -= researchWindow.Toggle;
        Service.PluginInterface.UiBuilder.OpenConfigUi -= researchWindow.Toggle;
        windowSystem.RemoveAllWindows();
        recorder.Dispose();
    }

    private void OnCommand(string command, string arguments) => researchWindow.Toggle();
}
