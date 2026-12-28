using System;
using System.Collections.Generic;
using Game;
using UnityEngine;
using UnityEngine.Scripting;

namespace Aurora.PrivateRailway
{
    /// <summary>
    /// Creates the review panel once the game world exists. Registered at
    /// UIUpdate in Mod.OnLoad, next to the ghost system at Rendering.
    /// </summary>
    public sealed class PrivateRailwayReviewUISystem : GameSystemBase
    {
        [Preserve]
        protected override void OnCreate()
        {
            base.OnCreate();
            PrivateRailwayReviewPanel.Ensure();
        }

        [Preserve]
        protected override void OnUpdate()
        {
        }
    }

    /// <summary>
    /// In-game stakeholder-review panel, drawn with Unity IMGUI like the
    /// Land Office panel: no cohtml/Game.UI assets, one MonoBehaviour.
    /// Labels are English because the default IMGUI font has no CJK glyphs.
    ///
    /// Toggle: Ctrl+Shift+P (no vanilla CS2 binding uses this chord), or
    /// open it from a selected Land Office tender offer ("Review" button),
    /// which loads that company's proposal anchored on the tendered parcel
    /// and shows its ghost. Everything runs in-mod; no external server.
    /// </summary>
    public sealed class PrivateRailwayReviewPanel : MonoBehaviour
    {
        private static PrivateRailwayReviewPanel s_Instance;

        private bool m_Visible;
        // Right of the Land Office panel (which sits at x=18..442) so the
        // two IMGUI windows never overlap.
        private Rect m_Window = new Rect(470f, 80f, 460f, 640f);
        private Vector2 m_Scroll;
        private PrivateRailwayProposal m_Proposal;
        private readonly Dictionary<ReviewCondition, bool> m_Checked =
            new Dictionary<ReviewCondition, bool>();
        private readonly List<string> m_Log = new List<string>();
        private readonly HashSet<string> m_TerrainAdapted = new HashSet<string>();

        public static PrivateRailwayReviewPanel Ensure()
        {
            if (s_Instance == null)
            {
                var host = new GameObject("AuroraPrivateRailway.ReviewPanel")
                {
                    hideFlags = HideFlags.HideAndDontSave,
                };
                DontDestroyOnLoad(host);
                s_Instance = host.AddComponent<PrivateRailwayReviewPanel>();
                Mod.Log.Info("private-railway review panel ready (Ctrl+Shift+P)");
            }
            return s_Instance;
        }

        /// <summary>
        /// Land Office link: open the review for a tender offer. Loads the
        /// bidding company's proposal with its terminus on the tendered
        /// parcel, shows the panel and draws the ghost immediately.
        /// </summary>
        public static void OpenForOffer(
            string companyName, int parcelX, int parcelZ, int offerPrice)
        {
            var panel = Ensure();
            panel.m_Proposal = PrivateRailwayReview.CreateProposalForOffer(
                companyName, parcelX, parcelZ, offerPrice);
            panel.m_Checked.Clear();
            foreach (ReviewCondition c in Enum.GetValues(typeof(ReviewCondition)))
            {
                panel.m_Checked[c] = false;
            }
            panel.m_Log.Clear();
            panel.m_Log.Add(
                $"Tender offer from {companyName} for parcel {parcelX}/{parcelZ} " +
                $"({offerPrice:N0}) referred to stakeholder review.");
            panel.m_Visible = true;
            panel.ShowGhost();
        }

        private void Awake()
        {
            ResetDemo();
        }

        private void ResetDemo()
        {
            m_Proposal = PrivateRailwayReview.CreateDemoProposal();
            m_Checked.Clear();
            foreach (ReviewCondition c in Enum.GetValues(typeof(ReviewCondition)))
            {
                m_Checked[c] = false;
            }
            m_Log.Clear();
            m_Log.Add("Demo proposal received. Owner consent starts below 2/3, " +
                      "so approval is blocked until a revision round.");
        }

        private void Update()
        {
            bool chord = (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
            if (chord && Input.GetKeyDown(KeyCode.P))
            {
                m_Visible = !m_Visible;
            }
        }

        private void OnGUI()
        {
            if (!m_Visible || m_Proposal == null)
            {
                return;
            }
            m_Window = GUILayout.Window(
                215215, m_Window, DrawWindow, "Private Railway - Stakeholder Review");
        }

        private void DrawWindow(int id)
        {
            PrivateRailwayProposal p = m_Proposal;
            ProposalCosts costs = PrivateRailwayReview.ComputeCosts(p);
            bool consentPasses = PrivateRailwayRules.ConsentPasses(p.Land);
            bool decided = p.Status == ProposalStatus.Approved
                || p.Status == ProposalStatus.Rejected;

            m_Scroll = GUILayout.BeginScrollView(m_Scroll);

            GUILayout.Label($"{p.CompanyName}  |  proposal {p.Id} v{p.Version}  |  status: {p.Status}");
            GUILayout.Label(
                $"Line from {p.BoundaryDirection} boundary gateway: " +
                $"{PrivateRailwayReview.RouteLengthMeters(p) / 1000.0:F1} km, " +
                $"{p.Stations.Count} stations, depot {p.DepotAreaSquareMeters / 10_000f:F1} ha" +
                (p.DepotNoiseMitigation ? " (noise mitigation)" : ""));
            GUILayout.Label(
                $"Headway peak {p.PeakHeadwayMinutes} min / off-peak {p.OffPeakHeadwayMinutes} min");
            foreach (ProposalStation st in p.Stations)
            {
                GUILayout.Label(
                    $"  {st.Name}: {st.DistanceFromBoundaryMeters / 1000f:F1} km from gateway, " +
                    $"fare {PrivateRailwayReview.FareToStation(p, st)} credits, " +
                    $"{st.Entrances} entrance(s)");
            }

            GUILayout.Space(6f);
            GUILayout.Label("Alignment vs terrain:");
            for (int i = 0; i < p.Segments.Count; i++)
            {
                ProposalSegment seg = p.Segments[i];
                GUILayout.Label($"  Seg {i + 1} {seg.Structure}: {seg.TerrainReason}");
            }

            GUILayout.Space(6f);
            GUILayout.Label("Costs (credits, terrain-adjusted):");
            GUILayout.Label($"  Civil works {costs.CivilWorks:N0} | stations {costs.Stations:N0} | depot {costs.Depot:N0}");
            GUILayout.Label($"  Land acquisition {costs.LandAcquisition:N0} | clearing compensation {costs.ClearingCompensation:N0}");
            GUILayout.Label($"  Rolling stock {costs.RollingStock:N0} | mitigation {costs.Mitigation:N0}");
            GUILayout.Label($"  Total {costs.Total:N0}");

            GUILayout.Space(6f);
            GUILayout.Label(
                $"Land: {p.Land.ParcelsSecured}/{p.Land.ParcelsTotal} parcels secured; " +
                $"affected {p.AffectedHouseholds} households, {p.AffectedShops} shops");
            GUILayout.Label(
                $"Consent: owners {p.Land.ConsentingOwnerRatio:P1}, " +
                $"land area {p.Land.ConsentingAreaRatio:P1} (each needs >= 66.7%)");
            GUILayout.Label(PrivateRailwayReview.ConsentReason(p));
            if (p.AppliedConditions.Count > 0)
            {
                GUILayout.Label("Conditions imposed so far:");
                foreach (ReviewCondition c in p.AppliedConditions)
                {
                    GUILayout.Label("  - " + PrivateRailwayReview.ConditionLabel(c));
                }
            }

            GUILayout.Space(6f);
            GUILayout.Label("Conditions to impose:");
            foreach (ReviewCondition c in Enum.GetValues(typeof(ReviewCondition)))
            {
                bool applied = p.AppliedConditions.Contains(c);
                GUI.enabled = !applied && !decided;
                m_Checked[c] = GUILayout.Toggle(
                    m_Checked[c] || applied,
                    PrivateRailwayReview.ConditionLabel(c) + (applied ? " (applied)" : ""));
                GUI.enabled = true;
            }

            GUILayout.Space(6f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Show ghost"))
            {
                ShowGhost();
            }
            if (GUILayout.Button("Clear ghost"))
            {
                PrivateRailwayGhostPreviewSystem.Instance?.Clear();
                m_Log.Add("Ghost cleared.");
            }
            if (GUILayout.Button("Reset demo"))
            {
                PrivateRailwayGhostPreviewSystem.Instance?.Clear();
                ResetDemo();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUI.enabled = consentPasses && !decided;
            if (GUILayout.Button("Approve + build"))
            {
                AddLog(PrivateRailwayReview.Approve(p, conditional: false));
                StartConstruction(p);
            }
            if (GUILayout.Button("Approve w/ conditions + build"))
            {
                // Checked-but-not-yet-applied conditions are imposed first,
                // then the approval is recorded against them.
                List<ReviewCondition> pending = PendingConditions();
                if (pending.Count > 0)
                {
                    AddLog(PrivateRailwayReview.RequestRevision(p, pending));
                }
                AddLog(PrivateRailwayReview.Approve(p, conditional: true));
                RefreshGhostIfShowing();
                StartConstruction(p);
            }
            GUI.enabled = !decided;
            if (GUILayout.Button("Request revision"))
            {
                AddLog(PrivateRailwayReview.RequestRevision(p, PendingConditions()));
                RefreshGhostIfShowing();
            }
            if (GUILayout.Button("Reject"))
            {
                AddLog(PrivateRailwayReview.Reject(p));
                PrivateRailwayGhostPreviewSystem.Instance?.Clear();
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            if (!consentPasses && !decided)
            {
                GUILayout.Label("Approve is disabled: " + PrivateRailwayReview.ConsentReason(p));
            }

            GUILayout.Space(6f);
            GUILayout.Label("Review log:");
            string[] logCopy;
            lock (m_Log) { logCopy = m_Log.ToArray(); }
            foreach (string line in logCopy)
            {
                GUILayout.Label("  " + line);
            }

            GUILayout.EndScrollView();
            GUI.DragWindow();
        }

        private List<ReviewCondition> PendingConditions()
        {
            var pending = new List<ReviewCondition>();
            foreach (KeyValuePair<ReviewCondition, bool> pair in m_Checked)
            {
                if (pair.Value && !m_Proposal.AppliedConditions.Contains(pair.Key))
                {
                    pending.Add(pair.Key);
                }
            }
            return pending;
        }

        private void ShowGhost()
        {
            PrivateRailwayGhostPreviewSystem ghost = PrivateRailwayGhostPreviewSystem.Instance;
            if (ghost == null)
            {
                m_Log.Add("Ghost system not available yet (load a city first).");
                return;
            }
            string key = m_Proposal.Id + ":v" + m_Proposal.Version;
            if (!m_TerrainAdapted.Contains(key))
            {
                m_TerrainAdapted.Add(key);
                AddLog(ghost.AdaptToTerrain(m_Proposal));
            }
            ghost.Show(PrivateRailwayReview.ToGhost(m_Proposal));
            lock (m_Log) { m_Log.Add($"Ghost shown for v{m_Proposal.Version} (terrain-adapted)."); }
        }

        private void RefreshGhostIfShowing()
        {
            PrivateRailwayGhostPreviewSystem ghost = PrivateRailwayGhostPreviewSystem.Instance;
            if (ghost != null && ghost.IsShowing
                && ghost.CurrentProposalId == m_Proposal.Id)
            {
                ghost.Show(PrivateRailwayReview.ToGhost(m_Proposal));
            }
        }

        private void AddLog(List<string> lines)
        {
            lock (m_Log) { m_Log.AddRange(lines); }
        }

        private void StartConstruction(PrivateRailwayProposal p)
        {
            if (p.Status != ProposalStatus.Approved)
            {
                return;
            }
            ShowGhost();
            PrivateRailwayConstructionTool tool = PrivateRailwayConstructionTool.Instance;
            if (tool == null)
            {
                lock (m_Log) { m_Log.Add("Construction tool not available yet (load a city first)."); }
                return;
            }
            tool.Begin(p, line =>
            {
                lock (m_Log) { m_Log.Add(line); }
            });
        }
    }
}
