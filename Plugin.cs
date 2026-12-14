using AmongUs.GameOptions;
using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Hazel;

namespace CheatWatch;

[BepInPlugin("local.cheatwatch", "CheatWatch", "0.1.0")]
[BepInProcess("Among Us.exe")]
public class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;

    public override void Load()
    {
        Logger = Log;
        new Harmony("local.cheatwatch").PatchAll();
        AddComponent<CheatMenu>();
        Log.LogInfo("CheatWatch загружен");
    }

    // Сообщение видно только тебе, сразу и с причиной
    internal static void Flag(PlayerControl p, string reason)
    {
        string text = $"[ЧИТ?] {p.Data.PlayerName}: {reason}";
        Logger.LogWarning(text);
        if (CheatMenu.CheatAlerts) Show(text);
    }

    internal static float LastMeeting;

    internal static void Show(string text)
    {
        if (!DestroyableSingleton<HudManager>.InstanceExists) return;
        var hud = DestroyableSingleton<HudManager>.Instance;
        hud.Notifier.AddDisconnectMessage(text); // всплывает на экране во время игры
    }

    internal static bool CanCheck(PlayerControl p) =>
        AmongUsClient.Instance != null &&
        ShipStatus.Instance != null && p != null &&
        p.Data != null && p.Data.Role != null;
}

[HarmonyPatch(typeof(PlayerControl), nameof(PlayerControl.HandleRpc))]
static class PlayerRpcPatch
{
    static void Prefix(PlayerControl __instance, byte callId)
    {
        if (!Plugin.CanCheck(__instance)) return;
        bool impostor = __instance.Data.Role.IsImpostor;

        switch ((RpcCalls)callId)
        {
            // Хост сам рассылает убийства, поэтому чужое такое сообщение подозрительно
            case RpcCalls.MurderPlayer when AmongUsClient.Instance.AmHost:
                Plugin.Flag(__instance, "убийство в обход хоста");
                break;
            case RpcCalls.MurderPlayer when !impostor:
                Plugin.Flag(__instance, "мирный совершил убийство");
                break;
            case RpcCalls.CheckMurder when !impostor:
                Plugin.Flag(__instance, "мирный пытается убить");
                break;
            case RpcCalls.CompleteTask when impostor:
                Plugin.Flag(__instance, "предатель выполнил задание");
                break;
            case RpcCalls.SendChat when !__instance.Data.IsDead
                    && MeetingHud.Instance == null
                    && ExileController.Instance == null
                    // запас на опоздавшие после собрания сообщения
                    && UnityEngine.Time.time - Plugin.LastMeeting > 6f:
                Plugin.Flag(__instance, "чат вне собрания");
                break;
        }
    }
}

[HarmonyPatch(typeof(PlayerPhysics), nameof(PlayerPhysics.HandleRpc))]
static class VentRpcPatch
{
    static void Prefix(PlayerPhysics __instance, byte callId)
    {
        var p = __instance.myPlayer;
        if (!Plugin.CanCheck(p) || (RpcCalls)callId != RpcCalls.EnterVent) return;

        if (!p.Data.Role.IsImpostor && p.Data.Role.Role != RoleTypes.Engineer)
            Plugin.Flag(p, "залез в люк без нужной роли");
    }
}

[HarmonyPatch(typeof(HudManager), nameof(HudManager.Update))]
static class MeetingTimePatch
{
    static void Postfix()
    {
        if (MeetingHud.Instance != null || ExileController.Instance != null)
            Plugin.LastMeeting = UnityEngine.Time.time;
    }
}

// Голоса через кнопку бана (в лобби и в игре)
[HarmonyPatch(typeof(VoteBanSystem), nameof(VoteBanSystem.AddVote))]
static class VoteKickPatch
{
    static string last;
    static float lastTime;

    static void Postfix(int srcClient, int clientId)
    {
        var voter = AmongUsClient.Instance.GetClient(srcClient);
        var target = AmongUsClient.Instance.GetClient(clientId);
        if (voter == null || target == null) return;

        string text = $"[БАН] {voter.PlayerName} голосует за кик: {target.PlayerName}";
        // один и тот же голос не показываем дважды подряд
        if (text == last && UnityEngine.Time.time - lastTime < 2f) return;
        last = text;
        lastTime = UnityEngine.Time.time;

        Plugin.Logger.LogInfo(text);
        if (CheatMenu.BanAlerts) Plugin.Show(text);
    }
}

// Меню открывается и закрывается клавишей F1
public class CheatMenu : UnityEngine.MonoBehaviour
{
    public static bool CheatAlerts = true;
    public static bool BanAlerts = true;
    bool open;

    public CheatMenu(System.IntPtr ptr) : base(ptr) { }

    void Update()
    {
        if (UnityEngine.Input.GetKeyDown(UnityEngine.KeyCode.F1)) open = !open;
    }

    void OnGUI()
    {
        if (!open) return;
        UnityEngine.GUI.Box(new UnityEngine.Rect(20, 100, 260, 120), "CheatWatch (F1)");
        if (UnityEngine.GUI.Button(new UnityEngine.Rect(35, 135, 230, 30),
                "Читы: " + (CheatAlerts ? "ВКЛ" : "ВЫКЛ")))
            CheatAlerts = !CheatAlerts;
        if (UnityEngine.GUI.Button(new UnityEngine.Rect(35, 175, 230, 30),
                "Голоса за бан: " + (BanAlerts ? "ВКЛ" : "ВЫКЛ")))
            BanAlerts = !BanAlerts;
    }
}

// Саботаж мирным. Такие запросы получает только хост
[HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.UpdateSystem),
    typeof(SystemTypes), typeof(PlayerControl), typeof(MessageReader))]
static class SabotagePatch
{
    static void Prefix(SystemTypes systemType, PlayerControl player, MessageReader msgReader)
    {
        if (!Plugin.CanCheck(player) || player.Data.Role.IsImpostor) return;

        // читаем копию, чтобы не сбить чтение самой игре
        byte amount = MessageReader.Get(msgReader).ReadByte();
        bool breakable = systemType is SystemTypes.Reactor or SystemTypes.Laboratory
            or SystemTypes.LifeSupp or SystemTypes.Comms
            or SystemTypes.Electrical or SystemTypes.HeliSabotage;

        if (systemType == SystemTypes.Sabotage || (breakable && amount == 128))
            Plugin.Flag(player, "саботаж, хотя не предатель");
    }
}
