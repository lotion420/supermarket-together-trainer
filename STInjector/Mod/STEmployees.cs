// STHelper employee tools: superman hire, max stats, free staff, roster, applicants.
//
// How the game stores staff (from NPC_Manager.EndDaySaveEmployeesValues / CmdHireEmployeeData):
//   hiredEmployeesData[i] = "NPCID|salary|7 skill values|name|hat|7 experience totals"
//   todaysEmployeesData[i] = "NPCID|salary|7 skill values"            (today's applicants)
//   employeesArray[i] is the spawned employee for hiredEmployeesData[i].
// Skill order everywhere: cashier, restocker, storage, security, technician, ordering, manufacturing.
// Skill value (1..10) = XP earned per action. Level = XP / 5000, clamped 1..100 (SetEmployeesLevels);
// levels drive work speed and walk speed (UpdateEmployeeStats).
using System;
using UnityEngine;

namespace STHelper
{
    public partial class HelperWindow
    {
        static readonly string[] Skills = { "cashier", "restocker", "storage", "security", "technician", "ordering", "manufacturing" };
        const int MaxSkillValue = 10;
        const int MaxLevelXP = 500000;   // 100 * 5000

        string supermanName = "Superman";
        bool showRoster = true;

        static object Npc() { return G.Instance("NPC_Manager"); }

        static Component EmployeeInfo(object npc, int slot)
        {
            var arr = G.Get(npc, "employeesArray") as GameObject[];
            var t = G.T("NPC_Info");
            if (arr == null || t == null || slot < 0 || slot >= arr.Length || arr[slot] == null) return null;
            return arr[slot].GetComponent(t);
        }

        static int IntF(object o, string f) { return Convert.ToInt32(G.Get(o, f)); }

        static int AverageLevel(Component info)
        {
            int sum = 0;
            foreach (var s in Skills) sum += IntF(info, s + "Level");
            return sum / Skills.Length;
        }

        // Write NPC_Info back into hiredEmployeesData in the game's own format and push it to clients.
        static void SaveEmployeeRecord(object npc, int slot, Component info)
        {
            var data = G.Get(npc, "hiredEmployeesData") as string[];
            if (data == null || slot >= data.Length) return;
            var parts = new string[18];
            parts[0] = IntF(info, "NPCID").ToString();
            parts[1] = IntF(info, "salary").ToString();
            for (int i = 0; i < 7; i++) parts[2 + i] = IntF(info, Skills[i] + "Value").ToString();
            parts[9] = (G.Get(info, "NPCName") as string ?? "Employee").Replace("|", "");
            parts[10] = IntF(info, "hatID").ToString();
            for (int i = 0; i < 7; i++) parts[11 + i] = IntF(info, Skills[i] + "Experience").ToString();
            string rec = string.Join("|", parts);
            data[slot] = rec;
            try { G.Call(npc, "RpcUpdateEmployeeValuesInClients", slot, rec); }
            catch (Exception e) { Log.W("Employee sync failed: " + (e.InnerException ?? e).Message); }
        }

        static bool MaxEmployee(object npc, int slot)
        {
            var info = EmployeeInfo(npc, slot);
            if (info == null) return false;
            foreach (var s in Skills)
            {
                G.SetSync(info, s + "Value", MaxSkillValue);
                G.SetSync(info, s + "Experience", MaxLevelXP);
            }
            G.Call(npc, "SetEmployeesLevels", info);   // game recomputes the 7 levels from XP
            SaveEmployeeRecord(npc, slot, info);
            return true;
        }

        static bool FreeEmployee(object npc, int slot)
        {
            var info = EmployeeInfo(npc, slot);
            if (info == null) return false;
            G.SetSync(info, "salary", 0);
            SaveEmployeeRecord(npc, slot, info);
            return true;
        }

        int ForEachEmployee(Func<object, int, bool> action)
        {
            var npc = Npc();
            var data = G.Get(npc, "hiredEmployeesData") as string[];
            if (data == null) return 0;
            int n = 0;
            for (int i = 0; i < data.Length; i++)
                if (!string.IsNullOrEmpty(data[i]) && action(npc, i)) n++;
            G.Call(npc, "UpdateEmployeeStats");   // re-apply walk speed from the new levels
            return n;
        }

        void MaxAllEmployees()
        {
            try { int n = ForEachEmployee(MaxEmployee); status = n == 0 ? "No employees hired" : "Maxed " + n + " employee" + (n == 1 ? "" : "s") + " (level 100)"; }
            catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; Log.W("MaxAll: " + (e.InnerException ?? e)); }
        }

        void FreeAllEmployees()
        {
            try { int n = ForEachEmployee(FreeEmployee); status = n == 0 ? "No employees hired" : n + " employee" + (n == 1 ? " works" : "s work") + " for free now"; }
            catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; Log.W("FreeAll: " + (e.InnerException ?? e)); }
        }

        // Applicants: set every skill value to 10 and push the new CV to clients.
        int MaxApplicants(object npc)
        {
            var today = G.Get(npc, "todaysEmployeesData") as string[];
            if (today == null) return 0;
            int n = 0;
            for (int i = 0; i < today.Length; i++)
            {
                if (string.IsNullOrEmpty(today[i])) continue;
                var p = today[i].Split('|');
                if (p.Length < 9) continue;
                for (int k = 2; k < 9; k++) p[k] = MaxSkillValue.ToString();
                today[i] = string.Join("|", p);
                try { G.Call(npc, "UpdateTodayEmployeesOnClients", i, today[i]); } catch { }
                n++;
            }
            RefreshEmployeeScreens();
            return n;
        }

        static void RefreshEmployeeScreens()
        {
            var t = G.T("EmployeesDataGeneration");
            if (t == null) return;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
            {
                try { G.Call(o, "SpawnUICVs"); } catch { }
                try { G.Call(o, "SpawnUIDismiss"); } catch { }
                try { G.Call(o, "UpdateValuesInEmployeesTab"); } catch { }
            }
        }

        void HireSuperman()
        {
            try
            {
                var npc = Npc();
                var hired = G.Get(npc, "hiredEmployeesData") as string[];
                var today = G.Get(npc, "todaysEmployeesData") as string[];
                if (hired == null || today == null) { status = "Store not loaded"; return; }

                int slot = Array.FindIndex(hired, string.IsNullOrEmpty);
                if (slot < 0) { status = "Every employee slot is full"; return; }
                int app = Array.FindIndex(today, s => !string.IsNullOrEmpty(s));
                if (app < 0) { status = "No applicants left today: use a reroll first"; return; }

                string name = supermanName.Replace("|", "").Trim();
                if (name.Length == 0) name = "Superman";

                // The hire command refuses when at the cap; raise the cap by one if needed.
                int max = IntF(npc, "maxEmployees"), count = IntF(npc, "numberOfHiredEmployees");
                if (count >= max) G.SetSync(npc, "maxEmployees", count + 1);

                MaxApplicants(npc);
                G.Call(npc, "UserCode_CmdHireEmployeeData__Int32__String", app, name);

                if (string.IsNullOrEmpty(hired[slot])) { status = "Hire was refused by the game"; return; }
                bool maxed = MaxEmployee(npc, slot);
                if (maxed) FreeEmployee(npc, slot);
                G.Call(npc, "UpdateEmployeeStats");
                RefreshEmployeeScreens();
                status = maxed ? "Hired " + name + ": level 100 in everything, works for free" : "Hired " + name + " (stats apply once they spawn)";
            }
            catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; Log.W("HireSuperman: " + (e.InnerException ?? e)); }
        }

        void FireEmployee(int slot)
        {
            try
            {
                var info = EmployeeInfo(Npc(), slot);
                string name = info != null ? G.Get(info, "NPCName") as string : "employee";
                G.Call(Npc(), "UserCode_CmdDismissEmployeeData__Int32", slot);
                RefreshEmployeeScreens();
                status = "Dismissed " + name;
            }
            catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; Log.W("Fire: " + (e.InnerException ?? e)); }
        }

        // ---------------------------------------------------------------- UI (Employees tab, below the sliders)
        void DrawEmployeeTools(bool host)
        {
            var npc = Npc();
            if (npc == null) return;

            BeginCard("Superman employee");
            Muted("Hires one of today's applicants as a level-100 employee in every job who works for free.");
            GUILayout.BeginHorizontal();
            supermanName = GUILayout.TextField(supermanName, 24, sField, GUILayout.ExpandWidth(true));
            if (GUILayout.Button("Hire superman", sBtnAccent, GUILayout.Width(150))) HireSuperman();
            GUILayout.EndHorizontal();
            EndCard();

            BeginCard("Whole team");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Max everyone's stats", sBtnAccent)) MaxAllEmployees();
            if (GUILayout.Button("Everyone works free", sBtn)) FreeAllEmployees();
            GUILayout.EndHorizontal();
            if (GUILayout.Button("Max today's applicants (all skills 10)", sBtn))
            {
                try { int n = MaxApplicants(npc); status = n == 0 ? "No applicants left today" : "Maxed " + n + " applicants"; }
                catch (Exception e) { status = "Error: " + (e.InnerException ?? e).Message; }
            }
            Muted("Max stats = level 100 in all 7 jobs (faster work and walking) and top learning rate. Saved with your store at the end of the day.");
            EndCard();

            var hired = G.Get(npc, "hiredEmployeesData") as string[];
            if (hired == null) return;
            BeginCard(null);
            GUILayout.BeginHorizontal();
            GUILayout.Label("ROSTER", sHeader);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(showRoster ? "Hide" : "Show", sBtnSmall, GUILayout.Width(52))) showRoster = !showRoster;
            GUILayout.EndHorizontal();
            if (showRoster)
            {
                int shown = 0;
                for (int i = 0; i < hired.Length; i++)
                {
                    if (string.IsNullOrEmpty(hired[i])) continue;
                    var info = EmployeeInfo(npc, i);
                    shown++;
                    GUILayout.BeginHorizontal();
                    if (info == null)
                    {
                        GUILayout.Label("Slot " + (i + 1) + " (not spawned yet)", sMuted);
                        GUILayout.EndHorizontal();
                        continue;
                    }
                    string name = G.Get(info, "NPCName") as string ?? "?";
                    int lvl = AverageLevel(info), salary = IntF(info, "salary");
                    GUILayout.Label(name, sLabel, GUILayout.Width(110));
                    GUILayout.Label("Lv " + lvl, lvl >= 100 ? Text(12, cGreen, FontStyle.Bold) : sMuted, GUILayout.Width(50));
                    GUILayout.Label(salary == 0 ? "free" : "$" + salary + "/day", sMuted, GUILayout.Width(70));
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Max", sBtnSmall, GUILayout.Width(44))) { MaxEmployee(npc, i); G.Call(npc, "UpdateEmployeeStats"); status = name + " is now level 100"; }
                    if (GUILayout.Button("Free", sBtnSmall, GUILayout.Width(44))) { FreeEmployee(npc, i); status = name + " works for free"; }
                    if (GUILayout.Button("Fire", sBtnDangerSmall, GUILayout.Width(44))) FireEmployee(i);
                    GUILayout.EndHorizontal();
                }
                if (shown == 0) Muted("No employees hired yet.");
            }
            EndCard();
        }
    }
}
