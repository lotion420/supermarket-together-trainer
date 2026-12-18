// STHelper quality-of-life: one-click shelf filling and instant demolition debris cleanup.
//
// Shelf filling: one click normally runs InteractableContainer.ContainerAddItem -> Data_Container.AddItemToRow,
// which moves ONE product from the held box (PlayerNetwork.extraParameter2 = count left) onto that row.
// When we see the held box's count drop (the game just placed one), we find the row the player is
// looking at and repeat the game's own ContainerAddItem until the box is empty or the row is full.
// Works for clients too: placing is done by the local player and synced by the game itself.
//
// Debris: after a sledgehammer demolition, DemolishDebrisControl holds the debris pieces under
// debrisParentOBJ; each is normally removed by a hammer hit -> CmdRemoveDebris(index)
// (no authority needed). We call the same thing for every active piece.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace STHelper
{
    public partial class HelperWindow
    {
        bool oneClickFill = true;
        bool autoCleanDebris = true;
        int lastBoxPid = -1, lastBoxCount = -1;
        float nextDebrisCheck;
        readonly Dictionary<int, float> debrisSent = new Dictionary<int, float>();

        static Component LocalPlayerNetwork()
        {
            var p = LocalPlayerController();
            var t = G.T("PlayerNetwork");
            return p != null && t != null ? p.GetComponent(t) : null;
        }

        void BuildStep()
        {
            if (oneClickFill) FillStep();
            if (autoCleanDebris && Time.unscaledTime >= nextDebrisCheck)
            {
                nextDebrisCheck = Time.unscaledTime + 0.2f;
                int n = CleanDebris(false);
                if (n > 0) status = "Cleaned " + n + " debris";
            }
        }

        // ---------------------------------------------------------------- one-click fill
        void FillStep()
        {
            var pn = LocalPlayerNetwork();
            if (pn == null) { lastBoxPid = -1; return; }
            int equipped = IntF(pn, "equippedItem");
            int pid = IntF(pn, "extraParameter1");
            int count = IntF(pn, "extraParameter2");
            if (equipped != 1) { lastBoxPid = -1; return; }   // 1 = holding a product box

            if (pid == lastBoxPid && pid >= 0 && count < lastBoxCount && count > 0)
            {
                var ic = AimedContainer();
                if (ic != null)
                {
                    int placed = 0;
                    for (int i = 0; i < 500; i++)
                    {
                        int before = IntF(pn, "extraParameter2");
                        try { G.Call(ic, "ContainerAddItem"); }
                        catch (Exception e) { Log.W("Fill stopped: " + (e.InnerException ?? e).Message); break; }
                        int after = IntF(pn, "extraParameter2");
                        if (after >= before) break;          // row full, wrong product, or cooldown
                        placed += before - after;
                        if (after <= 0) break;               // box empty
                    }
                    if (placed > 0) status = "Placed " + (placed + 1) + " items in one click";
                    count = IntF(pn, "extraParameter2");
                }
            }
            lastBoxPid = pid;
            lastBoxCount = count;
        }

        // The shelf row under the screen centre, found the same way the game does it (colliders in front of the camera).
        static Component AimedContainer()
        {
            var cam = Camera.main;
            var t = G.T("InteractableContainer");
            if (cam == null || t == null) return null;
            var hits = Physics.RaycastAll(cam.transform.position, cam.transform.forward, 5f, ~0, QueryTriggerInteraction.Collide);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));
            foreach (var h in hits)
            {
                var c = h.collider.GetComponent(t) ?? h.collider.GetComponentInParent(t);
                if (c == null) continue;
                if (Convert.ToBoolean(G.Get(c, "isStorageShelf"))) return null;   // storage takes whole boxes already
                return c;
            }
            return null;
        }

        // ---------------------------------------------------------------- debris
        int CountDebris()
        {
            var t = G.T("DemolishDebrisControl");
            if (t == null) return 0;
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
            {
                var parent = G.Get(o, "debrisParentOBJ") as GameObject;
                if (parent == null) continue;
                foreach (Transform ch in parent.transform) if (ch.gameObject.activeSelf) n++;
            }
            return n;
        }

        // Returns the number of debris pieces removed (or requested, when not host).
        int CleanDebris(bool force)
        {
            var t = G.T("DemolishDebrisControl");
            if (t == null) return 0;
            bool host = G.IsHost;
            int n = 0;
            foreach (var o in UnityEngine.Object.FindObjectsOfType(t))
            {
                var mb = o as MonoBehaviour;
                var parent = G.Get(o, "debrisParentOBJ") as GameObject;
                if (mb == null || parent == null || Convert.ToBoolean(G.Get(o, "beingDestroyed"))) continue;

                // As a client the piece only disappears after the host answers; don't resend every frame.
                int id = mb.GetInstanceID();
                float last;
                if (!host && !force && debrisSent.TryGetValue(id, out last) && Time.unscaledTime - last < 2f) continue;

                bool any = false;
                for (int i = 0; i < parent.transform.childCount; i++)
                {
                    if (!parent.transform.GetChild(i).gameObject.activeSelf) continue;
                    try
                    {
                        if (host) G.Call(o, "UserCode_CmdRemoveDebris__Int32", i);
                        else G.Call(o, "CmdRemoveDebris", i);
                        n++; any = true;
                    }
                    catch (Exception e) { Log.W("Debris clean failed: " + (e.InnerException ?? e).Message); break; }
                }
                if (any) debrisSent[id] = Time.unscaledTime;
            }
            return n;
        }

        // ---------------------------------------------------------------- UI (Store tab, top)
        void DrawBuildTools()
        {
            BeginCard("Quick building");
            oneClickFill = Switch("One-click shelf filling", oneClickFill);
            Muted("Hold a product box and click a shelf once: the whole box goes in (until the row is full).");
            GUILayout.Space(4);
            autoCleanDebris = Switch("Auto-clean sledgehammer debris", autoCleanDebris);
            Muted("Rubble from walls you knock down disappears right away.");
            int debris = CountDebris();
            if (debris > 0 && GUILayout.Button("Clean " + debris + " debris now", sBtn))
            {
                int n = CleanDebris(true);
                status = n == 0 ? "No debris" : "Cleaned " + n + " debris";
            }
            EndCard();
        }
    }
}
