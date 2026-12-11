using System;
using Godot;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace Retry;

internal static class RunAbandonment
{
    private static SerializableRun RequireSave(ReadSaveResult<SerializableRun> result) =>
        result.Success && result.SaveData != null ? result.SaveData :
        throw new InvalidOperationException($"Unable to read run for history: {result.Status}");

    public static void PerformAbandon(bool writeHistory, bool inProgress)
    {
        var saves = SaveManager.Instance;
        if (writeHistory)
        {
            var save = inProgress ? RunManager.Instance.ToSave(preFinishedRoom: null) : RequireSave(saves.LoadRunSave());
            GameCompatibility.WriteAbandonedHistory(save);
        }

        // Graceful cleanup resets combat state before the next room loads.
        if (inProgress)
            RunManager.Instance.CleanUp(graceful: true);
        saves.DeleteCurrentRun();
        GD.Print($"{RetryMod.LogPrefix}abandon: writeHistory={writeHistory} inProgress={inProgress}");
    }

    public static void PerformMultiplayerAbandon(bool writeHistory, ulong localPlayerId)
    {
        var saves = SaveManager.Instance;
        if (writeHistory)
        {
            GameCompatibility.WriteAbandonedHistory(RequireSave(saves.LoadAndCanonicalizeMultiplayerRunSave(localPlayerId)));
        }

        // Multiplayer has a separate active slot, independent of the solo run.
        saves.DeleteCurrentMultiplayerRun();
        GD.Print($"{RetryMod.LogPrefix}multiplayer abandon: writeHistory={writeHistory} localPlayerId={localPlayerId}");
    }
}
