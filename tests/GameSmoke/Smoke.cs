using System.Reflection;
using Godot;
using HarmonyLib;
using Retry;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Unlocks;
using MegaCrit.Sts2.Core.Platform.Steam;

[ModInitializer("Initialize")]
public static class Smoke
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static bool fired;
    static NGame Game => NGame.Instance ?? throw new InvalidOperationException("NGame is unavailable");
    static Assembly Mod => typeof(RetryMod).Assembly;
    static object? Call(string type, string method, params object?[] args) => Mod.GetType("Retry." + type)!.GetMethod(method, All)!.Invoke(null, args);
    static void Flag(string name, bool value) => Mod.GetType("Retry.RetryContext")!.GetField(name, All)!.SetValue(null, value);
    public static void Initialize()
    {
        GD.Print("COMPAT_SMOKE_USERDIR=" + OS.GetUserDataDir());
        if (SteamInitializer.Initialized || !OS.GetUserDataDir().Contains("RetryTheSpireCompat")) throw new Exception("Isolated user directory required");
        SaveManager.Instance.SettingsSave.SeenEaDisclaimer = true;
        new Harmony("retry.compat.unlocks").Patch(typeof(SaveManager).GetMethod("GenerateUnlockStateFromProgress"), prefix: new HarmonyMethod(typeof(Smoke).GetMethod(nameof(AllUnlocks))));
        new Harmony("retry.compat.smoke").Patch(typeof(NMainMenu).GetMethod("_Ready"), postfix: new HarmonyMethod(typeof(Smoke).GetMethod(nameof(Ready))));
    }
    public static bool AllUnlocks(ref UnlockState __result) { __result = UnlockState.all; return false; }
    public static void Ready(NMainMenu __instance)
    {
        if (fired) return; fired = true;
        __instance.GetTree().CreateTimer(2).Timeout += () => _ = Run();
    }
    static async Task Delay(double seconds) => await Game.ToSignal(Game.GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
    static void Require(bool value, string message) { if (!value) throw new Exception(message); }

    static async Task CheckHistoryEntries(string historyFile, int act, int floor)
    {
        var saves = SaveManager.Instance;
        var history = saves.LoadRunHistory(historyFile).SaveData!;
        var player = history.Players.Single();
        var entry = history.MapPointHistory[act][floor];
        await Game.ReturnToMainMenu();
        foreach (var useBrowser in new[] { false, true })
        {
            foreach (var choice in new[] { RetryAbandonModal.Choice.Cancel, RetryAbandonModal.Choice.AbandonNoSave, RetryAbandonModal.Choice.AbandonSave })
            {
                var saved = saves.LoadRunSave().SaveData!;
                var historyNames = saves.GetAllRunHistoryNames().ToHashSet();
                if (useBrowser)
                {
                    NActMapBrowser.Open(history, player);
                    await Delay(1);
                    var session = typeof(NActMapBrowser).GetField("Session", All)!.GetValue(null)!;
                    var visited = (List<MapCoord>[])session.GetType().GetField("_actVisited", All)!.GetValue(session)!;
                    NActMapBrowser.HandleMapPointClick(visited[act][floor]);
                    var commit = session.GetType().GetProperty("Commit", All)!.GetValue(session)!;
                    commit.GetType().GetMethod("CommitRetry", All)!.Invoke(commit, null);
                }
                else
                    RetryRunner.OnHistoryNodeClicked(history, entry, history.MapPointHistory.Take(act).Sum(a => a.Count) + floor + 1, player);
                await Delay(.5);
                var popup = ((Node)NModalContainer.Instance!.OpenModal!).GetNode<NVerticalPopup>("VerticalPopup");
                var button = choice switch
                {
                    RetryAbandonModal.Choice.Cancel => popup.NoButton,
                    RetryAbandonModal.Choice.AbandonSave => popup.YesButton,
                    _ => popup.YesButton.GetParent().GetNode<NPopupYesNoButton>("AbandonNoSaveButton")
                };
                button.EmitSignal(NClickableControl.SignalName.Released, button);
                if (choice == RetryAbandonModal.Choice.AbandonNoSave)
                    button.EmitSignal(NClickableControl.SignalName.Released, button);
                await Delay(.5);
                if (choice == RetryAbandonModal.Choice.Cancel)
                {
                    Require(!RunManager.Instance.IsInProgress && saves.LoadRunSave().SaveData!.StartTime == saved.StartTime, "cancel changed active slot");
                }
                else
                {
                    for (int i = 0; i < 80 && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not RestSiteRoom; i++)
                        await Delay(.25);
                    await Delay(1);
                    var state = RunManager.Instance.DebugOnlyGetState()!;
                    Require(state.CurrentActIndex == act && state.ActFloor == floor + 1 && state.CurrentRoom is RestSiteRoom rest && rest.Options.Count > 0, "history confirmation failed to enter playable rest site");
                    var heal = ((RestSiteRoom)state.CurrentRoom!).Options.Single(o => o.OptionId == "HEAL");
                    var healButton = NRestSiteRoom.Instance!.GetButtonForOption(heal)!;
                    Require(healButton.IsVisibleInTree(), "rest button is hidden");
                    if (DisplayServer.GetName() != "headless")
                    {
                        using var frame = Game.GetViewport().GetTexture().GetImage();
                        Require(frame.SavePng($"user://history-rest-browser-{useBrowser}.png") == Error.Ok, "screenshot failed");
                    }
                    var creature = state.Players[0].Creature;
                    var hp = creature.CurrentHp;
                    healButton.Call("OnRelease");
                    for (int i = 0; i < 20 && creature.CurrentHp == hp; i++)
                        await Delay(.25);
                    Require(creature.CurrentHp > hp, "rest action did not heal the player");
                    if (choice == RetryAbandonModal.Choice.AbandonSave)
                    {
                        var recorded = saves.LoadRunHistory($"{saved.StartTime}.run").SaveData;
                        Require(recorded?.WasAbandoned == true, "abandoned history missing");
                        historyNames.Add($"{saved.StartTime}.run");
                    }
                    await Game.ReturnToMainMenu();
                }
                Require(historyNames.SetEquals(saves.GetAllRunHistoryNames()), "unexpected history files after confirmation");
                GD.Print($"COMPAT_SMOKE_PASS history-entry browser={useBrowser} choice={choice}");
            }
        }
    }
    static async Task Run()
    {
        int exitCode = 0;
        try
        {
            var modes = Enum.GetNames<GameMode>().Contains("Blitz") ? new[] { "Standard", "Dread", "Blitz" } : new[] { "Standard", "Custom" };
            foreach (var name in modes)
            {
                var mode = Enum.Parse<GameMode>(name);
                var character = ModelDb.AllCharacters.First(c => c.GetType().Name == (Enum.GetNames<GameMode>().Contains("Blitz") ? "Fool" : "Ironclad"));
                var target = new RetryTarget { Seed = "TEST12345678", GameMode = mode, Ascension = 0 };
                target.Player.NetId = 1; target.Player.CharacterId = character.Id;
                Flag("IsRetrying", true); Flag("SkipNextNeowEntry", true);
                var state = await (Task<RunState>)Call("GameCompatibility", "StartSingleplayer", character, ActModel.GetDefaultList(), new List<ModifierModel>(), target)!;
                Call("RetryContext", "ResetAll");
                var point = state.Map!.StartingMapPoint.Children.First(p => p.PointType == MapPointType.Monster);
                await RunManager.Instance.EnterMapCoord(point.coord);
                await Delay(1);
                Require(CombatManager.Instance.IsInProgress, "combat not initialized");
                if (SaveManager.Instance.CurrentRunSaveTask is { } task) await task;
                var save = SaveManager.Instance.LoadRunSave().SaveData!;
                Require(save != null, "room save missing");
                var floor = state.MapPointHistory[state.CurrentActIndex].Count - 1;
                target.SourceStartTime = save!.StartTime; target.TargetActIndex = state.CurrentActIndex; target.TargetFloorIndex = floor;
                var native = Call("NativeRunSnapshot", "Find", save.StartTime, state.Rng.StringSeed, state.CurrentActIndex, floor);
                Require(native != null, "native snapshot was not captured");
                Call("NativeRunSnapshot", "ValidateForRestore", save.StartTime, state.Rng.StringSeed, state.CurrentActIndex, floor);
                foreach (var action in new[] { "Exact", "RerollShuffle", "RerollShuffle", "RerollEncounter" })
                {
                    var copy = SaveManager.Instance.LoadRunSave().SaveData!;
                    var restartMode = Enum.Parse(Mod.GetType("Retry.RestartMode")!, action);
                    Call("RoomSaveTransform", "PrepareLoadedSave", copy, restartMode);
                    await (Task)Call("RoomReload", "RestartSingleplayerAsync", RunState.FromSerializable(copy), copy)!;
                    await Delay(.5);
                    Require(CombatManager.Instance.IsInProgress, "combat missing after " + action);
                    GD.Print("COMPAT_SMOKE_PASS " + name + " " + action);
                }
                RunManager.Instance.CleanUp(true);
                await (Task)Call("SingleplayerHistoryLauncher", "LaunchAsync", target)!;
                await Delay(.5);
                Require(CombatManager.Instance.IsInProgress, "history retry did not enter combat");
                Require(RunManager.Instance.ToSave(null).GameMode.ToString() == name, "history mode changed");
                GD.Print("COMPAT_SMOKE_PASS " + name + " native-history " + character.GetType().Name);
                var persisted = SaveManager.Instance.LoadRunSave().SaveData!;
                var expected = (SerializableRun)native!;
                Require(persisted.RunTime == expected.RunTime, "native history room-entry timer changed");
                foreach (var kv in expected.SerializableRng.Rngs)
                    Require(persisted.SerializableRng.Rngs[kv.Key].Equals(kv.Value), "native history room-entry RNG changed: " + kv.Key);
                GD.Print("COMPAT_SMOKE_PASS " + name + " persisted-room-entry");
                if (name == "Standard" && System.Environment.GetEnvironmentVariable("RETRY_SMOKE_REST_HISTORY") is string historyFile)
                    await CheckHistoryEntries(historyFile, 2, 13);
                RunManager.Instance.CleanUp(true);
                await Delay(.5);
            }
            GD.Print("COMPAT_SMOKE_SUCCESS");
        }
        catch (Exception ex) { exitCode = 1; GD.PrintErr("COMPAT_SMOKE_FAIL " + ex); }
        finally { Game.GetTree().Quit(exitCode); }
    }
}
