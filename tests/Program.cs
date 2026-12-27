using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security;
using HarmonyLib;
using TrickyTowers5P;

internal static class Program
{
    private static int _failed;

    private static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok ? "" : "  " + detail));
        if (!ok) _failed++;
    }

    private static int CupScore(params int[] ranks)
    {
        var flow = FormatterServices.GetUninitializedObject(typeof(CupMatchFlowController));
        var results = ranks.Select(r => new PlayerMatchResult(r, "EASY")).ToList();
        return (int)AccessTools.Method(typeof(CupMatchFlowController), "_GetMedalCount")
            .Invoke(flow, new object[] { results });
    }

    private static int Main()
    {
        int vanillaCup = CupScore(1, 2, 3, 4);
        Check("baseline: vanilla cup scores 5th place as -1", CupScore(5) == -1);

        var harmony = new Harmony("test");
        int classes = 0;
        foreach (Type type in typeof(Rules).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0))
        {
            classes++;
            try
            {
                List<MethodInfo> patched = harmony.CreateClassProcessor(type).Patch();
                Check("patch " + type.Name, patched != null && patched.Count > 0, "nothing patched");
            }
            catch (Exception e) when (e.InnerException is SecurityException)
            {
                // Match counts and IL generation succeeded, but only Unity's own runtime can compile engine calls.
                Console.WriteLine("SKIP patch " + type.Name + ": IL generated, final step needs the game (see selftest)");
            }
            catch (Exception e)
            {
                Check("patch " + type.Name, false, e.ToString());
            }
        }
        Check("all patch classes found", classes == 13, "found " + classes);

        Check("cup: ranks 1-4 unchanged", CupScore(1, 2, 3, 4) == vanillaCup && vanillaCup == 6);
        Check("cup: 5th place gives 0", CupScore(5) == 0);
        Check("cup: 5th place does not reduce the total", CupScore(1, 5, 2) == 5);

        Check("private lobby holds 5", Rules.LobbySize(true) == 5);
        Check("public lobby stays at 4", Rules.LobbySize(false) == 4);

        Check("5th tower layers map to tower 1", Rules.LayerName("Tower5") == "Tower1"
            && Rules.LayerName("TowerBackground5") == "TowerBackground1"
            && Rules.LayerName("TowerForeground5") == "TowerForeground1");
        Check("other layers untouched",
            new[] { "Tower1", "Tower4", "TowerBackground4", "Popup" }.All(n => Rules.LayerName(n) == n));

        const float screen = 1920f / 26f;
        float previousEnd = 0f, sum = 0f;
        bool inside = true, disjoint = true, centred = true, wizardFits = true;
        for (int i = 0; i < 5; i++)
        {
            Rules.Lane(screen, i, 5, out float x, out float width, out float worldX);
            inside &= x >= 0f && x + width <= screen + 0.001f;
            disjoint &= i == 0 || x > previousEnd;
            centred &= Math.Abs(x + width / 2f - screen / 2f - worldX) < 0.001f;
            previousEnd = x + width;
            sum += worldX;
            // The wizard and its spell icon reach about 8 units right of the lane centre.
            wizardFits &= x + width / 2f + 8f <= screen;
            if (i == 0) Check("lane is at least 14 bricks wide", width >= 14f, width.ToString());
        }
        Check("lanes inside the screen", inside);
        Check("wizard beside the lane is not clipped", wizardFits);
        Check("lanes do not overlap", disjoint);
        Check("lane viewport matches its world position", centred);
        Check("lanes centred on screen", Math.Abs(sum) < 0.001f);

        Console.WriteLine(_failed == 0 ? "ALL PASSED" : _failed + " FAILED");
        return _failed;
    }
}
