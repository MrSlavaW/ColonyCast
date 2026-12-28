using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace ColonyCast
{
    // One colonist binding, persisted in the save file.
    public class ColonistBinding : IExposable
    {
        public string thingId;
        public string pawnName;
        public string status = "alive"; // alive | dead | archived
        public string userId;
        public string opaqueId;
        public string displayName;
        public string boundSource; // auto | manual

        public bool IsBound => !string.IsNullOrEmpty(userId) || !string.IsNullOrEmpty(opaqueId);

        public void ExposeData()
        {
            Scribe_Values.Look(ref thingId, "thingId");
            Scribe_Values.Look(ref pawnName, "pawnName");
            Scribe_Values.Look(ref status, "status", "alive");
            Scribe_Values.Look(ref userId, "userId");
            Scribe_Values.Look(ref opaqueId, "opaqueId");
            Scribe_Values.Look(ref displayName, "displayName");
            Scribe_Values.Look(ref boundSource, "boundSource");
        }
    }

    // Colonist registry GameComponent: bindings + roster snapshots for server sync.
    // Roster status lifecycle: alive -> dead (corpse present) -> gone (body destroyed/absent)
    // which the server records as "archived" until the streamer acts on the record.
    public class ColonistRegistryComponent : GameComponent
    {
        // Stable identity of this save's colony, generated once and persisted in the save.
        // The server scopes rosters by it so multiple saves on one channel do not mix.
        public string colonyId;

        public Dictionary<string, ColonistBinding> bindings = new Dictionary<string, ColonistBinding>();

        // Viewer silver balances as of this save (identity key -> amount).
        // The save is authoritative: adopted by the server at session start,
        // refreshed from the server on every sync during the session.
        public Dictionary<string, long> balances = new Dictionary<string, long>();

        // Set on load/new colony: next sync adopts these balances into the server.
        public bool AdoptPending = true;

        // Sync response returned by the server; applied on the main thread next tick.
        public ColonistListResponse PendingResponse;

        public ColonistRegistryComponent(Game game)
        {
        }

        public static ColonistRegistryComponent Get()
        {
            return Current.Game?.GetComponent<ColonistRegistryComponent>();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref colonyId, "colonyId");
            if (string.IsNullOrEmpty(colonyId)) colonyId = System.Guid.NewGuid().ToString("N");
            // Pre-save refresh: when the game (auto/manual save) is about to write
            // this component, pull the freshest balances from the server first so
            // the persisted snapshot is never up to 60s stale. Synchronous with a
            // hard timeout; on any failure the last synced balances are kept.
            if (Scribe.mode == LoadSaveMode.Saving) RefreshBalancesFromServer();
            Scribe_Collections.Look(ref bindings, "colonistBindings", LookMode.Deep);
            if (bindings == null) bindings = new Dictionary<string, ColonistBinding>();
            Scribe_Collections.Look(ref balances, "balances", LookMode.Value);
            if (balances == null) balances = new Dictionary<string, long>();
        }

        private void RefreshBalancesFromServer()
        {
            try
            {
                if (!ColonyCastSettings.initialiseSuccessful || string.IsNullOrEmpty(ColonyCastSettings.token)) return;
                var fresh = ColonyCastAPI.GetBalances(colonyId, System.TimeSpan.FromSeconds(2.5));
                if (fresh == null) return; // unreachable/slow server: keep last synced values
                balances.Clear();
                foreach (var e in fresh)
                {
                    if (!string.IsNullOrEmpty(e.userId)) balances[e.userId] = e.balance;
                }
            }
            catch (System.Exception ex)
            {
                Log.Warning("ColonyCast: pre-save balance refresh failed (" + ex.Message + "); saving last synced balances.");
            }
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            if (string.IsNullOrEmpty(colonyId)) colonyId = System.Guid.NewGuid().ToString("N");
            AdoptPending = true;
            // Upgrade the startup token to a colony-scoped one now that the save is loaded.
            if (!string.IsNullOrEmpty(ColonyCastSettings.secret) &&
                ColonyCastAPI.AuthSecret(ColonyCastSettings.secret, out var tok, colonyId))
            {
                ColonyCastSettings.token = tok;
                ColonyCastSettings.initialiseSuccessful = true;
            }
        }

        public ColonistBinding EnsureBinding(string thingId, string pawnName = null)
        {
            if (!bindings.TryGetValue(thingId, out var b))
            {
                b = new ColonistBinding { thingId = thingId, pawnName = pawnName };
                bindings[thingId] = b;
            }
            else if (!string.IsNullOrEmpty(pawnName))
            {
                b.pawnName = pawnName;
            }
            return b;
        }

        public void ApplySyncResponse(ColonistListResponse resp)
        {
            if (resp == null) return;
            ApplyServerRows(resp.colonists);
            if (resp.balances != null)
            {
                balances.Clear();
                foreach (var e in resp.balances)
                {
                    if (!string.IsNullOrEmpty(e.userId)) balances[e.userId] = e.balance;
                }
            }
        }

        public void ApplyServerRows(List<ColonistRow> rows)
        {
            if (rows == null) return;
            foreach (var row in rows)
            {
                if (row == null || string.IsNullOrEmpty(row.thingId)) continue;
                // Prune unbound archived ghosts so other colonies'/old saves' records
                // do not accumulate in this save's registry forever.
                if (row.status == "archived" && string.IsNullOrEmpty(row.userId) && string.IsNullOrEmpty(row.opaqueId))
                {
                    bindings.Remove(row.thingId);
                    continue;
                }
                var b = EnsureBinding(row.thingId, row.name);
                b.status = string.IsNullOrEmpty(row.status) ? b.status : row.status;
                b.userId = row.userId;
                b.opaqueId = row.opaqueId;
                b.displayName = row.displayName;
                b.boundSource = row.boundSource;
                if (b.IsBound) RenamePawnToLogin(row.thingId, b.displayName);
            }
        }

        // Immediate local application of a server-returned binding row (manual
        // bind/archive from the window) without waiting for the next sync.
        public void ApplyRowLocally(ColonistRow row)
        {
            if (row == null) return;
            ApplyServerRows(new List<ColonistRow> { row });
        }

        public void ClearBindingLocal(string thingId)
        {
            if (bindings.TryGetValue(thingId, out var b))
            {
                b.userId = null;
                b.opaqueId = null;
                b.displayName = null;
                b.boundSource = null;
            }
        }

        private static bool IsPlausibleLogin(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 25) return false;
            if (long.TryParse(s, out _)) return false;
            if (s.Length > 1 && s[0] == 'U' && s.Skip(1).All(char.IsDigit)) return false; // opaque id, not a name
            return s.All(c => char.IsLetterOrDigit(c) || c == '_');
        }

        // When a binding arrives from the server (raffle win / manual rebind), reflect
        // the viewer's Twitch login as the pawn's nickname so the colony sees who owns whom.
        private static void RenamePawnToLogin(string thingId, string login)
        {
            if (!IsPlausibleLogin(login)) return;
            Pawn pawn = null;
            var map = Find.CurrentMap;
            if (map != null)
                pawn = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.ThingID == thingId);
            if (pawn == null)
                pawn = Find.World?.worldPawns?.AllPawnsAlive.FirstOrDefault(p => p.ThingID == thingId);
            if (pawn?.Name is NameTriple nt && nt.Nick != login)
            {
                pawn.Name = new NameTriple(nt.First, login, nt.Last);
            }
        }

        // Auto-bind freshly spawned purchase pawns to their buyer (called from
        // PawnCreationManager generators + ItemAction race branch, main thread).
        // boughtBy is the Twitch opaque id today, or the numeric user id after
        // Identity Link; "Poll" wins have no single buyer and stay unbound.
        public static void BindSpawnedPawns(IEnumerable<Thing> things, string boughtBy)
        {
            if (string.IsNullOrEmpty(boughtBy) || boughtBy == "Poll") return;
            var reg = Get();
            if (reg == null) return;
            bool numericId = long.TryParse(boughtBy, out _);
            foreach (var t in things)
            {
                if (!(t is Pawn pawn) || !pawn.IsColonist) continue; // animals/goods are not colonists
                var b = reg.EnsureBinding(pawn.ThingID, pawn.Name?.ToStringFull);
                b.status = "alive";
                b.userId = numericId ? boughtBy : null;
                b.opaqueId = numericId ? null : boughtBy;
                b.displayName = boughtBy;
                b.boundSource = "auto";
                string thingId = pawn.ThingID;
                string userId = b.userId;
                string opaqueId = b.opaqueId;
                Task.Run(() => ColonyCastAPI.BindColonist(thingId, userId, opaqueId, boughtBy));
            }
        }

        // Full in-game trait tooltip text: degree description + stat effects.
        private static string TraitFullDescription(RimWorld.Trait t, Pawn p)
        {
            var parts = new List<string>();
            var dd = t.CurrentData;
            if (dd != null)
            {
                if (!string.IsNullOrEmpty(dd.description)) parts.Add(dd.description);
                if (dd.statOffsets != null)
                {
                    foreach (var o in dd.statOffsets)
                    {
                        if (o.stat == null) continue;
                        parts.Add($"{o.stat.label}: {(o.value >= 0f ? "+" : "")}{o.value.ToString("0.##")}");
                    }
                }
                if (dd.statFactors != null)
                {
                    foreach (var f in dd.statFactors)
                    {
                        if (f.stat == null || Math.Abs(f.value - 1f) < 0.001f) continue;
                        parts.Add($"{f.stat.label}: {((f.value - 1f) * 100f).ToString("+0;-0")}%");
                    }
                }
            }
            if (parts.Count == 0 && !string.IsNullOrEmpty(t.def?.description)) parts.Add(t.def.description);
            return parts.Count > 0 ? ResolvePawnPlaceholders(string.Join("\n", parts), p) : null;
        }

        // RimWorld trait texts contain [PAWN_*] placeholders resolved only by
        // the in-game character card; resolve the common ones for the webclient.
        private static string ResolvePawnPlaceholders(string text, Pawn p)
        {
            if (string.IsNullOrEmpty(text) || p == null) return text;
            string nameDef = p.Name?.ToStringShort ?? p.LabelShort;
            string firstName = p.Name is NameTriple nt ? nt.First : nameDef;
            bool female = p.gender == Gender.Female;
            string pronoun = female ? "she" : "he";
            string possessive = female ? "her" : "his";
            string objective = female ? "her" : "him";

            text = System.Text.RegularExpressions.Regex.Replace(text,
                @"[\[{](PAWN_[A-Za-z]+)[\]}]",
                m =>
                {
                    string token = m.Groups[1].Value;
                    string value;
                    switch (token)
                    {
                        case "PAWN_possessive": value = possessive; break;
                        case "PAWN_objective": value = objective; break;
                        case "PAWN_pronoun": value = pronoun; break;
                        case "PAWN_firstname": value = firstName; break;
                        case "PAWN_age": value = ((int)p.ageTracker.AgeBiologicalYears).ToString(); break;
                        case "PAWN_label": value = p.LabelShort; break;
                        default: value = nameDef; break; // nameDef/nameIndef/name/unknown
                    }
                    int i = m.Index;
                    bool sentenceStart = i == 0 ||
                        (i >= 2 && text[i - 1] == ' ' && (text[i - 2] == '.' || text[i - 2] == '\n')) ||
                        (i >= 1 && text[i - 1] == '\n');
                    if (sentenceStart && value.Length > 0 && char.IsLetter(value[0]))
                        value = char.ToUpperInvariant(value[0]) + value.Substring(1);
                    return value;
                });
            return text;
        }

        // Vanilla character-card snapshot for the webclient profile view.
        // Modded traits/backstories/skills/hediffs come through their defs.
        private static PawnProfile BuildProfile(Pawn p)
        {
            try
            {
                var prof = new PawnProfile
                {
                    gender = p.gender.ToString(),
                    ageYears = (int)Math.Round(p.ageTracker.AgeBiologicalYearsFloat),
                    backstoryChild = p.story?.Childhood?.title ?? p.story?.Childhood?.defName,
                    backstoryAdulthood = p.story?.Adulthood?.title ?? p.story?.Adulthood?.defName,
                    traits = new List<ProfileTrait>(),
                    incapableOf = new List<string>(),
                    skills = new List<ProfileSkill>()
                };
                if (p.story?.traits != null)
                {
                    foreach (var t in p.story.traits.allTraits)
                    {
                        string label = t.LabelCap;
                        if (!string.IsNullOrEmpty(label))
                            prof.traits.Add(new ProfileTrait { label = label, description = TraitFullDescription(t, p) });
                    }
                }
                foreach (var wt in DefDatabase<WorkTypeDef>.AllDefs)
                {
                    if (p.WorkTagIsDisabled(wt.workTags))
                    {
                        string label = !string.IsNullOrEmpty(wt.labelShort) ? wt.labelShort
                            : !string.IsNullOrEmpty(wt.label) ? wt.label : wt.defName;
                        if (!string.IsNullOrEmpty(label))
                            label = char.ToUpperInvariant(label[0]) + label.Substring(1);
                        prof.incapableOf.Add(label);
                    }
                }
                if (p.skills != null)
                {
                    foreach (var s in p.skills.skills)
                    {
                        prof.skills.Add(new ProfileSkill
                        {
                            defName = s.def.defName,
                            label = s.def.label,
                            level = s.Level,
                            passion = s.passion == Passion.Major ? "major" : s.passion == Passion.Minor ? "minor" : "none"
                        });
                    }
                }
                var health = new ProfileHealth
                {
                    conditions = new List<ProfileCondition>(),
                    capacities = new List<ProfileCapacity>()
                };
                if (p.health?.hediffSet != null)
                {
                    health.painPct = (int)Math.Round(p.health.hediffSet.PainTotal * 100f);
                    float cons = p.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness);
                    health.consciousnessPct = (int)Math.Round(Mathf.Clamp01(cons) * 100f);
                    foreach (var capDef in DefDatabase<PawnCapacityDef>.AllDefs)
                    {
                        float lvl = p.health.capacities.GetLevel(capDef);
                        health.capacities.Add(new ProfileCapacity
                        {
                            defName = capDef.defName,
                            label = capDef.label,
                            pct = (int)Math.Round(Mathf.Clamp01(lvl) * 100f)
                        });
                    }
                    float bleedRate = p.health.hediffSet.BleedRateTotal;
                    health.bleedingPct = (int)Math.Round(bleedRate * 100f);
                    if (bleedRate > 0.001f)
                    {
                        int ticks = HealthUtility.TicksUntilDeathDueToBloodLoss(p);
                        if (ticks < GenDate.TicksPerDay)
                        {
                            float hours = ticks / (float)GenDate.TicksPerHour;
                            health.bleedTimeToDeath = hours < 1f ? "<1h" : Math.Round(hours, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "h";
                        }
                        else if (ticks < GenDate.TicksPerDay * 5)
                        {
                            float days = ticks / (float)GenDate.TicksPerDay;
                            health.bleedTimeToDeath = Math.Round(days, 1).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "d";
                        }
                        else
                        {
                            health.bleedTimeToDeath = "no danger";
                        }
                    }
                    foreach (var h in p.health.hediffSet.hediffs)
                    {
                        if (h.def == null) continue;
                        string label = h.def == HediffDefOf.BloodLoss ? (string)h.def.LabelCap : h.LabelCap;
                        if (string.IsNullOrEmpty(label)) continue;
                        string partLabel = h.Part?.LabelCap;
                        if (!string.IsNullOrEmpty(partLabel))
                        {
                            if (partLabel.StartsWith("Right ")) partLabel = "R. " + partLabel.Substring(6);
                            else if (partLabel.StartsWith("Left ")) partLabel = "L. " + partLabel.Substring(5);
                        }
                        string status = null;
                        if (h.Bleeding) status = "Bleeding";
                        else if (h.IsTended()) status = "Tended";
                        else if (h is Hediff_MissingPart) status = "Missing";
                        else if (h.def == HediffDefOf.BloodLoss && h.CurStage != null && !string.IsNullOrEmpty(h.CurStage.label))
                            status = h.CurStage.label;
                        else if (h.def.lethalSeverity > 0f && h.Severity > 0f)
                            status = ((int)Math.Round(h.Severity * 100f)) + "%";
                        string tip = null;
                        try
                        {
                            tip = h.GetTooltip(p, false);
                            if (!string.IsNullOrEmpty(tip))
                                tip = System.Text.RegularExpressions.Regex.Replace(tip, "<[^>]+>", "").Trim();
                        }
                        catch { }
                        health.conditions.Add(new ProfileCondition
                        {
                            label = label,
                            part = partLabel,
                            severityPct = (int)Math.Round(h.Severity * 100f),
                            status = status,
                            tooltip = tip
                        });
                    }
                }
                prof.health = health;
                return prof;
            }
            catch (Exception e)
            {
                Log.Warning($"ColonyCast: profile build failed for {p.ThingID}: {e.Message}");
                return null;
            }
        }

        // Snapshot of the colony roster for the server. Must be called on the main thread.
        public List<ColonistRosterEntry> CollectEntries()
        {
            var entries = new List<ColonistRosterEntry>();
            var seen = new HashSet<string>();

            // Alive colonists: colony bar (on a loaded map) union world pawns
            // (caravan/away colonists are still alive, just not on this map).
            var alivePawns = new List<Pawn>();
            var map = Find.CurrentMap;
            if (map != null)
            {
                foreach (var p in Find.ColonistBar.GetColonistsInOrder())
                {
                    if (p != null && !p.Dead) alivePawns.Add(p);
                }
            }
            var worldObjects = Find.WorldObjects;
            if (worldObjects != null)
            {
                // Colony members away in player caravans are not on the colonist bar
                // of the loaded map, but they are still our colonists. Everyone else
                // (guests, prisoners, slaves, stranded world pawns) is excluded.
                foreach (var caravan in worldObjects.Caravans)
                {
                    if (caravan == null || caravan.Faction == null || !caravan.Faction.IsPlayer) continue;
                    foreach (var p in caravan.PawnsListForReading)
                    {
                        if (p != null && p.IsColonist && !p.Dead)
                        {
                            alivePawns.Add(p);
                        }
                    }
                }
            }
            foreach (var p in alivePawns)
            {
                if (!seen.Add(p.ThingID)) continue;
                entries.Add(new ColonistRosterEntry
                {
                    thingId = p.ThingID,
                    name = p.Name?.ToStringFull ?? p.LabelShort,
                    status = "alive",
                    profile = BuildProfile(p)
                });
            }

            // Dead colonists whose corpse still exists on the loaded map.
            if (map != null)
            {
                foreach (var t in map.listerThings.AllThings)
                {
                    if (t is Corpse corpse && corpse.InnerPawn != null)
                    {
                        var ip = corpse.InnerPawn;
                        if (seen.Contains(ip.ThingID)) continue;
                        if (ip.Faction == null || !ip.Faction.IsPlayer) continue;
                        if (ip.RaceProps == null || !ip.RaceProps.Humanlike) continue;
                        if (!ip.IsColonist && !bindings.ContainsKey(ip.ThingID)) continue;
                        seen.Add(ip.ThingID);
                        entries.Add(new ColonistRosterEntry
                        {
                            thingId = ip.ThingID,
                            name = ip.Name?.ToStringFull ?? ip.LabelShort,
                            status = "dead",
                            profile = BuildProfile(ip)
                        });
                    }
                }
            }

            // Anything we knew about that is no longer alive or present as a corpse
            // has had its body destroyed/removed -> "gone" (server records "archived").
            foreach (var known in bindings.Values.ToList())
            {
                if (seen.Contains(known.thingId)) continue;
                if (known.status == "archived") continue;
                entries.Add(new ColonistRosterEntry
                {
                    thingId = known.thingId,
                    name = known.pawnName,
                    status = "gone"
                });
            }

            return entries;
        }
    }
}
