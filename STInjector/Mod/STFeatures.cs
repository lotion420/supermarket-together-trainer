// STHelper feature pages: Employees, Customers, Store, Time.
// All of these are store (server) values, so they only work for the host.
// Server-side command bodies (UserCode_Cmd*) are called directly: we ARE the server when hosting,
// so this skips Mirror's client->server hop and any authority checks, and the game's own Rpc
// calls inside those bodies still push the result to every client.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace STHelper
{
    public partial class HelperWindow
    {
        // ---------------------------------------------------------------- scaled tweaks
        // A multiplier on one or more float fields. The game's own value is captured when the slider
        // leaves x1 and put back when it returns to x1 (or the helper unloads).
        class Scaled
        {
            readonly string typeName;
            readonly string[] fields;
            readonly Func<float, float, float> calc;
            readonly Action<object> after;
            public float Mult = 1f;
            object target;
            float[] bases;
            float applied = 1f;

            public Scaled(string typeName, Func<float, float, float> calc, Action<object> after, params string[] fields)
            { this.typeName = typeName; this.calc = calc; this.after = after; this.fields = fields; }

            public bool Apply()
            {
                var t = G.Instance(typeName);
                if (t == null) { target = null; return false; }
                if (!ReferenceEquals(t, target)) { target = t; applied = 1f; }   // new store loaded: fresh defaults
                if (Mult == applied) return false;
                if (applied == 1f)
                {
                    bases = new float[fields.Length];
                    for (int i = 0; i < fields.Length; i++) bases[i] = Convert.ToSingle(G.Get(t, fields[i]));
                }
                for (int i = 0; i < fields.Length; i++)
                    G.SetSync(t, fields[i], Mult == 1f ? bases[i] : calc(bases[i], Mult));
                applied = Mult;
                if (after != null) after(t);
                return true;
            }
        }

        // Employee walk speed: game sets agent speed = 2.5 + 2.5 * extraEmployeeSpeedFactor.
        readonly Scaled empSpeed = new Scaled("NPC_Manager", (b, m) => m * (1f + b) - 1f,
            t => G.Call(t, "UpdateEmployeeStats"), "extraEmployeeSpeedFactor");
        // Seconds per item placed on a shelf / scanned at the till (lower = faster).
        readonly Scaled empWork = new Scaled("NPC_Manager", (b, m) => b / m, null, "employeeItemPlaceWait", "productCheckoutWait");
        // Money multiplier applied when an employee cashier takes payment.
        readonly Scaled cashierIncome = new Scaled("NPC_Manager", (b, m) => b * m, null, "extraCheckoutMoney");
        // Customer self-checkout scan time range.
        readonly Scaled selfCheckout = new Scaled("NPC_Manager", (b, m) => b / m, null, "minSelfCheckoutWait", "maxSelfCheckoutWait");

        // ---------------------------------------------------------------- overrides
        // An int field forced to a value while enabled; the game's value is restored when disabled.
        class Forced
        {
            readonly string typeName, field;
            public bool On;
            public int Value;
            object target;
            int saved;
            bool holding;

            public Forced(string typeName, string field, int value) { this.typeName = typeName; this.field = field; Value = value; }

            public int Current { get { var t = G.Instance(typeName); return t == null ? 0 : Convert.ToInt32(G.Get(t, field)); } }

            public void Step()
            {
                var t = G.Instance(typeName);
                if (t == null) { target = null; holding = false; return; }
                if (!ReferenceEquals(t, target)) { target = t; holding = false; }
                if (On)
                {
                    if (!holding) { saved = Convert.ToInt32(G.Get(t, field)); holding = true; }
                    if (Convert.ToInt32(G.Get(t, field)) != Value) G.SetSync(t, field, Value);
                }
                else if (holding)
                {
                    G.SetSync(t, field, saved);
                    holding = false;
                }
            }
        }

        readonly Forced maxCustomers = new Forced("GameData", "maxCustomersNPCs", 20);
        readonly Forced productsPerCustomer = new Forced("GameData", "maxProductsCustomersToBuy", 10);

        bool noStrikes;
        bool keepShelvesFull;
        bool freezeTime;
        float frozenAt;
        float daySpeed = 1f;
        float nextSlowStep;
        readonly Dictionary<int, int[]> shelfSnap = new Dictionary<int, int[]>();

        // ---------------------------------------------------------------- per-frame work
        void FeatureStep()
        {
            if (!G.IsHost) return;
            var gd = G.Instance("GameData");
            if (gd == null) return;

            // Time runs every frame so it stays smooth.
            float tod = Convert.ToSingle(G.Get(gd, "timeOfDay"));
            if (freezeTime)
            {
                if (Mathf.Abs(tod - frozenAt) > 0.0001f) G.SetSync(gd, "timeOfDay", frozenAt);
            }
            else if (daySpeed != 1f)
            {
                // The game advances time only while timeFactor < 10 (it parks it at 50 after closing).
                float tf = Convert.ToSingle(G.Get(gd, "timeFactor"));
                if (tf > 0f && tf < 10f)
                {
                    float extra = (daySpeed - 1f) * Time.deltaTime / tf / 60f;
                    G.SetSync(gd, "timeOfDay", Mathf.Clamp(tod + extra, 0f, 24f));
                }
            }

            if (Time.unscaledTime < nextSlowStep) return;
            nextSlowStep = Time.unscaledTime + 0.25f;

            if (empSpeed.Apply()) status = "Employee speed x" + empSpeed.Mult.ToString("0.##");
            if (empWork.Apply()) status = "Employee work speed x" + empWork.Mult.ToString("0.#");
            if (cashierIncome.Apply()) status = "Cashier income x" + cashierIncome.Mult.ToString("0.#");
            if (selfCheckout.Apply()) status = "Self-checkout speed x" + selfCheckout.Mult.ToString("0.#");
            maxCustomers.Step();
            productsPerCustomer.Step();

            var npc = G.Instance("NPC_Manager");
            if (npc != null && noStrikes && G.Get(npc, "employeesOnRiot") is bool && (bool)G.Get(npc, "employeesOnRiot"))
            {
                G.SetSync(npc, "employeesOnRiot", false);
                status = "Ended an employee strike";
            }
            if (npc != null && keepShelvesFull) ShelfStep(npc);
        }

        void FeaturesRestore()
        {
            try
            {
                empSpeed.Mult = empWork.Mult = cashierIncome.Mult = selfCheckout.Mult = 1f;
                maxCustomers.On = productsPerCustomer.On = false;
                freezeTime = false; daySpeed = 1f; keepShelvesFull = false; noStrikes = false;
                if (G.IsHost)
                {
                    empSpeed.Apply(); empWork.Apply(); cashierIncome.Apply(); selfCheckout.Apply();
                    maxCustomers.Step(); productsPerCustomer.Step();
                }
            }
            catch (Exception e) { Log.W("FeaturesRestore: " + e.Message); }
        }

        // Shelves store [productID, count] pairs. Remember the highest count seen per row and put it
        // back whenever customers take items. Changing a row's product resets that row's memory.
        void ShelfStep(object npc)
        {
            var shelves = G.Get(npc, "shelvesOBJ") as GameObject;
            var dcType = G.T("Data_Container");
            if (shelves == null || dcType == null) return;
            int refilled = 0;
            foreach (Transform ch in shelves.transform)
            {
                var dc = ch.GetComponent(dcType);
                if (dc == null) continue;
                var arr = G.Get(dc, "productInfoArray") as int[];
                if (arr == null) continue;
                int key = dc.GetInstanceID();
                int[] snap;
                if (!shelfSnap.TryGetValue(key, out snap) || snap.Length != arr.Length)
                {
                    shelfSnap[key] = (int[])arr.Clone();
                    continue;
                }
                for (int r = 0; r + 1 < arr.Length; r += 2)
                {
                    int pid = arr[r], cnt = arr[r + 1];
                    if (pid != snap[r]) { snap[r] = pid; snap[r + 1] = cnt; continue; }
                    if (cnt > snap[r + 1]) snap[r + 1] = cnt;
                    else if (cnt < snap[r + 1] && pid >= 0)
                    {
                        G.Call(dc, "UserCode_CmdUpdateArrayValues__Int32__Int32__Int32", r, pid, snap[r + 1]);
                        refilled++;
                    }
                }
            }
            if (refilled > 0) status = "Refilled " + refilled + " shelf row" + (refilled == 1 ? "" : "s");
        }

        // ---------------------------------------------------------------- actions
        static Component GameDataComponent(string typeName)
        {
            var gd = G.Instance("GameData") as Component;
            var t = G.T(typeName);
            return gd != null && t != null ? gd.GetComponent(t) : null;
        }

        int CountLocked(bool[] a) { int n = 0; if (a != null) foreach (var b in a) if (!b) n++; return n; }

        void UnlockAllLicenses()
        {
            var gd = G.Instance("GameData");
            var pl = G.Instance("ProductListing");
            var tiers = G.Get(pl, "unlockedProductTiers") as bool[];
            if (gd == null || tiers == null) { status = "Store not loaded"; return; }
            int n = 0;
            for (int i = 0; i < tiers.Length; i++)
            {
                if (tiers[i]) continue;
                // The game's acquire command costs 1 franchise point; add it first so this is free.
                G.SetSync(gd, "gameFranchisePoints", Convert.ToInt32(G.Get(gd, "gameFranchisePoints")) + 1);
                G.Call(gd, "UserCode_CmdAcquireFranchise__Int32", i);
                n++;
            }
            status = n == 0 ? "All product licenses already owned" : "Unlocked " + n + " product licenses";
        }

        void UnlockAllPerks()
        {
            var um = GameDataComponent("UpgradesManager");
            var perks = G.Get(um, "extraUpgrades") as bool[];
            if (perks == null) { status = "Store not loaded"; return; }
            int n = 0;
            for (int i = 0; i < perks.Length; i++)
            {
                if (perks[i]) continue;
                try { G.Call(um, "UserCode_CmdAcquirePerk__Int32__Int32", i, 0); n++; }
                catch (Exception e) { Log.W("Perk " + i + " failed: " + (e.InnerException ?? e).Message); }
            }
            status = n == 0 ? "All perks already owned" : "Unlocked " + n + " perks";
        }

        int CountTrash() { var t = G.T("TrashSpawn"); return t == null ? 0 : UnityEngine.Object.FindObjectsOfType(t).Length; }

        void CleanAllTrash()
        {
            var t = G.T("TrashSpawn");
            if (t == null) return;
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
            {
                try { G.Call(o, "UserCode_CmdClearTrash"); n++; }
                catch (Exception e) { Log.W("Trash clear failed: " + (e.InnerException ?? e).Message); }
            }
            status = n == 0 ? "No trash to clean" : "Cleaned " + n + " trash";
        }

        int CountBroken()
        {
            var list = G.Get(G.Instance("NPC_Manager"), "brokenFurnitureList") as System.Collections.IList;
            return list == null ? 0 : list.Count;
        }

        void FixAllFurniture()
        {
            var list = G.Get(G.Instance("NPC_Manager"), "brokenFurnitureList") as System.Collections.IList;
            if (list == null) return;
            var copy = new List<GameObject>();
            foreach (var o in list) { var go = o as GameObject; if (go != null) copy.Add(go); }
            int n = 0;
            foreach (var go in copy)
                foreach (var mb in go.GetComponents<MonoBehaviour>())
                {
                    if (mb == null || mb.GetType().GetMethod("UserCode_CmdFixBreakingEvent",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic) == null) continue;
                    try { G.Call(mb, "UserCode_CmdFixBreakingEvent"); n++; }
                    catch (Exception e) { Log.W("Fix failed: " + (e.InnerException ?? e).Message); }
                    break;
                }
            status = n == 0 ? "Nothing is broken" : "Repaired " + n + " item" + (n == 1 ? "" : "s");
        }

        void SetTime(float hour)
        {
            var gd = G.Instance("GameData");
            if (gd == null) return;
            G.SetSync(gd, "timeOfDay", hour);
            frozenAt = hour;
            status = "Time set to " + Clock(hour);
        }

        void OpenStore()
        {
            var gd = G.Instance("GameData");
            if (gd == null) return;
            G.Call(gd, "UserCode_CmdOpenSupermarket");
            status = (bool)G.Get(gd, "isSupermarketOpen") ? "Store is open" : "Could not open (place a checkout first?)";
        }

        void EndDayNow()
        {
            var gd = G.Instance("GameData");
            if (gd == null) return;
            freezeTime = false;
            // Do what the game does at closing time (WorkingDayControl), then press its End Day button.
            if (Convert.ToSingle(G.Get(gd, "timeOfDay")) <= 22.5f) G.SetSync(gd, "timeOfDay", 22.6f);
            if ((bool)G.Get(gd, "isSupermarketOpen"))
            {
                G.SetSync(gd, "isSupermarketOpen", false);
                G.SetSync(gd, "timeFactor", 50f);
            }
            G.Call(gd, "UserCode_CmdEndDayFromButton");
            status = "Day ended";
        }

        static string Clock(float h)
        {
            h = Mathf.Repeat(h, 24f);
            int hh = (int)h, mm = (int)((h - hh) * 60f);
            return hh.ToString("00") + ":" + mm.ToString("00");
        }

        // ---------------------------------------------------------------- pages
        bool HostOnlyPage()
        {
            var gd = G.Instance("GameData");
            if (!NeedStore(gd)) return false;
            bool host = G.IsHost;
            HostBadge(host);
            return host;
        }

        void PageEmployees()
        {
            bool host = HostOnlyPage();
            if (G.Instance("GameData") == null) return;
            GUI.enabled = host;
            var npc = G.Instance("NPC_Manager");

            BeginCard("Speed");
            empSpeed.Mult = Slider("Walk speed", empSpeed.Mult, 1f, 5f, "x{v}", 0.25f, 1f);
            empWork.Mult = Slider("Work speed", empWork.Mult, 1f, 10f, "x{v}", 0.5f, 1f);
            Muted("Work speed = how fast they stock shelves and scan items at the till.");
            EndCard();

            BeginCard("Money");
            cashierIncome.Mult = Slider("Cashier income", cashierIncome.Mult, 1f, 5f, "x{v}", 0.5f, 1f);
            Muted("Multiplies what customers pay at tills staffed by an employee.");
            EndCard();

            if (npc != null)
            {
                BeginCard("Staff");
                int max = I(G.Get(npc, "maxEmployees"));
                int hired = I(G.Get(npc, "numberOfHiredEmployees"));
                GUILayout.BeginHorizontal();
                GUILayout.Label("Hired / max employees", sLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label(hired + " / " + max, sValue, GUILayout.Width(60));
                if (GUILayout.Button("−", sBtnSmall, GUILayout.Width(30)) && max > 1) { G.SetSync(npc, "maxEmployees", max - 1); status = "Max employees " + (max - 1); }
                if (GUILayout.Button("+", sBtnSmall, GUILayout.Width(30))) { G.SetSync(npc, "maxEmployees", max + 1); status = "Max employees " + (max + 1); }
                GUILayout.EndHorizontal();

                int rr = I(G.Get(npc, "rerollTimes"));
                GUILayout.BeginHorizontal();
                GUILayout.Label("Applicant rerolls left", sLabel);
                GUILayout.FlexibleSpace();
                GUILayout.Label(rr.ToString(), sValue, GUILayout.Width(60));
                if (GUILayout.Button("+1", sBtnSmall, GUILayout.Width(30))) { G.SetSync(npc, "rerollTimes", rr + 1); status = "Rerolls " + (rr + 1); }
                if (GUILayout.Button("+10", sBtnSmall, GUILayout.Width(40))) { G.SetSync(npc, "rerollTimes", rr + 10); status = "Rerolls " + (rr + 10); }
                GUILayout.EndHorizontal();

                noStrikes = Switch("Prevent employee strikes", noStrikes);
                Muted("Hiring above the normal cap can make the employees screen look odd.");
                EndCard();
                DrawEmployeeTools(host);
            }
            GUI.enabled = true;
        }

        void PageCustomers()
        {
            bool host = HostOnlyPage();
            if (G.Instance("GameData") == null) return;
            GUI.enabled = host;

            BeginCard("Crowd size");
            Row("Customers allowed in store now", maxCustomers.Current.ToString());
            maxCustomers.On = Switch("Override customer limit", maxCustomers.On);
            if (maxCustomers.On) maxCustomers.Value = (int)Slider("Limit", maxCustomers.Value, 1f, 80f, "{v}", 1f, 20f);
            Muted("More customers = more sales, but a very high number can lower your frame rate.");
            EndCard();

            BeginCard("Shopping");
            Row("Max items per customer now", productsPerCustomer.Current.ToString());
            productsPerCustomer.On = Switch("Override items per customer", productsPerCustomer.On);
            if (productsPerCustomer.On) productsPerCustomer.Value = (int)Slider("Items", productsPerCustomer.Value, 1f, 40f, "{v}", 1f, 10f);
            selfCheckout.Mult = Slider("Self-checkout speed", selfCheckout.Mult, 1f, 10f, "x{v}", 0.5f, 1f);
            EndCard();

            GUILayout.Space(4);
            Muted("Overrides are released when you switch them off, and the game recalculates its own values when the store next opens.");
            GUI.enabled = true;
        }

        void PageStore()
        {
            bool host = HostOnlyPage();
            if (G.Instance("GameData") == null) return;
            DrawBuildTools();
            GUI.enabled = host;

            BeginCard("Stock");
            bool want = Switch("Keep shelves full", keepShelvesFull);
            if (want != keepShelvesFull) { keepShelvesFull = want; shelfSnap.Clear(); status = want ? "Keep shelves full ON" : "Keep shelves full OFF"; }
            Muted("Every shelf row stays at the most items it has held, so customers never empty it. Stock a row once and it refills itself.");
            EndCard();

            BeginCard("Upkeep");
            int trash = CountTrash(), broken = CountBroken();
            GUILayout.BeginHorizontal();
            GUI.enabled = host && trash > 0;
            if (GUILayout.Button("Clean all trash (" + trash + ")", sBtn)) CleanAllTrash();
            GUI.enabled = host && broken > 0;
            if (GUILayout.Button("Repair everything (" + broken + ")", sBtn)) FixAllFurniture();
            GUI.enabled = host;
            GUILayout.EndHorizontal();
            EndCard();

            var tiers = G.Get(G.Instance("ProductListing"), "unlockedProductTiers") as bool[];
            var perks = G.Get(GameDataComponent("UpgradesManager"), "extraUpgrades") as bool[];
            BeginCard("Unlocks");
            if (tiers != null)
            {
                int locked = CountLocked(tiers);
                Row("Product licenses", (tiers.Length - locked) + " / " + tiers.Length);
                Bar(tiers.Length > 0 ? 1f - (float)locked / tiers.Length : 0f, locked == 0 ? cGreen : cAccent);
                GUI.enabled = host && locked > 0;
                if (GUILayout.Button(locked > 0 ? "Unlock all product licenses" : "All licenses owned", sBtnAccent)) UnlockAllLicenses();
                GUI.enabled = host;
                GUILayout.Space(6);
            }
            if (perks != null)
            {
                int locked = CountLocked(perks);
                Row("Perks", (perks.Length - locked) + " / " + perks.Length);
                Bar(perks.Length > 0 ? 1f - (float)locked / perks.Length : 0f, locked == 0 ? cGreen : cAccent);
                GUI.enabled = host && locked > 0;
                if (GUILayout.Button(locked > 0 ? "Unlock all perks" : "All perks owned", sBtnAccent)) UnlockAllPerks();
                GUI.enabled = host;
            }
            Muted("Both are free and saved with your store. They can't be undone, so back up your save first if unsure.");
            EndCard();
            GUI.enabled = true;
        }

        void PageTime()
        {
            bool host = HostOnlyPage();
            var gd = G.Instance("GameData");
            if (gd == null) return;
            GUI.enabled = host;

            float tod = Convert.ToSingle(G.Get(gd, "timeOfDay"));
            bool open = G.Get(gd, "isSupermarketOpen") is bool && (bool)G.Get(gd, "isSupermarketOpen");
            BeginCard("Clock");
            GUILayout.BeginHorizontal();
            GUILayout.Label(Clock(tod), sBig, GUILayout.Width(110));
            GUILayout.BeginVertical();
            GUILayout.Label("Day " + I(G.Get(gd, "gameDay")), Text(14, cText, FontStyle.Bold));
            GUILayout.Label(open ? "<color=#3DDC84>Store open</color>" : "<color=#8B91A1>Store closed</color>", sLabel);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            EndCard();

            BeginCard("Speed");
            bool f = Switch("Freeze time", freezeTime);
            if (f != freezeTime) { freezeTime = f; frozenAt = tod; status = f ? "Time frozen at " + Clock(tod) : "Time running"; }
            GUI.enabled = host && !freezeTime;
            daySpeed = Slider("Day speed", daySpeed, 0.25f, 10f, "x{v}", 0.25f, 1f);
            GUI.enabled = host;
            Muted("Day speed changes only the clock. Customers and employees move at normal speed.");
            EndCard();

            BeginCard("Jump to");
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("08:00", sBtn)) SetTime(8f);
            if (GUILayout.Button("12:00", sBtn)) SetTime(12f);
            if (GUILayout.Button("18:00", sBtn)) SetTime(18f);
            if (GUILayout.Button("22:00", sBtn)) SetTime(22f);
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUI.enabled = host && !open;
            if (GUILayout.Button("Open store", sBtnAccent)) OpenStore();
            GUI.enabled = host;
            if (GUILayout.Button("End day now", sBtnDanger)) EndDayNow();
            GUILayout.EndHorizontal();
            Muted("End day now closes the store, sends customers home and shows the day summary.");
            EndCard();
            GUI.enabled = true;
        }
    }
}
