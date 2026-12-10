using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using ArchoLink.Mcp;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace ArchoLink.Tools
{
    /// <summary>
    /// get_player_context (ArchoLink#33): what the player is looking at, so "should I sell this?" resolves
    /// to the right thing. Read-only; every game read is on the main thread through MainThread.Run.
    /// First match wins: trade dialog, then an open info card, then the selection, then what the mouse is
    /// over on the map or world. The result names its source so the assistant knows how sure to be.
    /// </summary>
    public static class PlayerContextTool
    {
        const int MaxListed = 10;

        /// <summary>The trade row the mouse was last over, kept by TradeHoverPatch (a Harmony hook).</summary>
        public static Tradeable HoveredTradeable;

        public static void Register(McpServer server)
        {
            server.AddTool(new McpTool
            {
                Name = "get_player_context",
                Description =
                    "What the player is looking at in the game right now, so questions like \"should I sell this?\" or " +
                    "\"is this any good?\" resolve to the right thing. Checks, first match wins: an open trade dialog " +
                    "(the row the mouse is over, or else the rows set to buy or sell, with quality, condition, stack size, market value and " +
                    "the trader's buy and sell prices), an open info card, the selected pawns, items, buildings or zone, " +
                    "and finally what the mouse was last over on the map or world map. `source` says which one matched. " +
                    "Use the result to advise (does it fit the colony's needs, is the price fair). Never buy, sell or " +
                    "change anything because of it unless the player explicitly asks. If nothing matches, it says so " +
                    "and whether take_screenshot is available as a visual fallback.",
                ReadOnly = true,
                InputSchema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                Handler = _ => MainThread.Run(Describe, requireColony: false),
            });
        }

        static JsonObject Describe()
        {
            if (Current.ProgramState != ProgramState.Playing)
                return NoContext("No game is loaded (the player is in the main menu).");
            return TradeContext() ?? InfoCardContext() ?? SelectionContext() ?? HoverContext() ?? NoContext(null);
        }

        // ---- 1. trade dialog ----

        static JsonObject TradeContext()
        {
            if (!TradeSession.Active || TradeSession.deal == null) return null;
            var deal = TradeSession.deal;
            var trader = TradeSession.trader;
            var json = new JsonObject
            {
                ["source"] = "trade dialog",
                ["trader"] = TraderJson(trader),
                ["giftMode"] = TradeSession.giftMode,
            };

            Tradeable hovered = HoveredTradeable;
            if (hovered != null && deal.AllTradeables.Contains(hovered))
            {
                json["match"] = "hovered row";
                json["items"] = new JsonArray(TradeableJson(hovered));
                return json;
            }

            var marked = deal.AllTradeables.Where(t => !t.IsCurrency && t.CountToTransfer != 0).ToList();
            if (marked.Count > 0)
            {
                json["match"] = "rows set to buy or sell";
                json["items"] = new JsonArray(marked.Take(MaxListed).Select(t => (JsonNode)TradeableJson(t)).ToArray());
                if (marked.Count > MaxListed) json["moreRows"] = marked.Count - MaxListed;
                return json;
            }

            json["match"] = "trade open, nothing set to buy or sell yet";
            json["tradeableRows"] = deal.AllTradeables.Count(t => !t.IsCurrency);
            json["note"] = "The trade dialog is open but no row has a count set, so there's no single item to point at. " +
                           "Ask the player which item they mean, or have them set it to buy or sell and ask again.";
            return json;
        }

        static JsonObject TraderJson(ITrader trader)
        {
            if (trader == null) return null;
            var json = new JsonObject { ["name"] = PlainText.Plain(trader.TraderName) };
            if (trader.TraderKind != null) json["kind"] = PlainText.Plain(trader.TraderKind.LabelCap);
            if (trader.Faction != null) json["faction"] = PlainText.Plain(trader.Faction.Name);
            return json;
        }

        static JsonObject TradeableJson(Tradeable t)
        {
            Thing thing = t.AnyThing;
            int colony = t.CountHeldBy(Transactor.Colony);
            int traderHas = t.CountHeldBy(Transactor.Trader);
            var json = thing != null ? ItemJson(thing, Math.Max(colony, traderHas)) : new JsonObject { ["label"] = PlainText.Plain(t.Label) };
            json.Remove("stackCount");
            json["colonyHas"] = colony;
            json["traderHas"] = traderHas;
            json["countSet"] = Math.Abs(t.CountToTransfer);
            json["action"] = t.ActionToDo == TradeAction.PlayerBuys ? "player buys" : t.ActionToDo == TradeAction.PlayerSells ? "player sells" : "none";
            if (!t.TraderWillTrade)
            {
                json["traderWillTrade"] = false;
                return json;
            }
            // The game's own price per unit, after the negotiator's and faction modifiers.
            if (traderHas > 0) json["buyPriceEach"] = Price(t, TradeAction.PlayerBuys);
            if (colony > 0) json["sellPriceEach"] = Price(t, TradeAction.PlayerSells);
            return json;
        }

        static JsonNode Price(Tradeable t, TradeAction action)
        {
            try { return Math.Round(t.GetPriceFor(action), 2); }
            catch (Exception) { return null; }
        }

        // ---- 2. an open info card ----

        static readonly FieldInfo InfoCardThing = typeof(Dialog_InfoCard).GetField("thing", BindingFlags.Instance | BindingFlags.NonPublic);
        static readonly FieldInfo InfoCardDef = typeof(Dialog_InfoCard).GetField("def", BindingFlags.Instance | BindingFlags.NonPublic);

        static JsonObject InfoCardContext()
        {
            var card = Find.WindowStack?.WindowOfType<Dialog_InfoCard>();
            if (card == null) return null;
            var thing = InfoCardThing?.GetValue(card) as Thing;
            if (thing != null)
                return new JsonObject { ["source"] = "info card", ["items"] = new JsonArray(ThingJson(thing)) };
            var def = InfoCardDef?.GetValue(card) as Def;
            if (def != null)
            {
                var json = new JsonObject
                {
                    ["source"] = "info card",
                    ["def"] = new JsonObject
                    {
                        ["defName"] = def.defName,
                        ["label"] = PlainText.Plain(def.LabelCap),
                        ["description"] = PlainText.Plain(def.description),
                    },
                };
                if (def is ThingDef td) json["def"]["baseMarketValue"] = Math.Round(td.BaseMarketValue, 2);
                return json;
            }
            return null;
        }

        // ---- 3. the selection ----

        static JsonObject SelectionContext()
        {
            if (WorldRendererUtility.WorldRendered)
            {
                var worldSelected = Find.WorldSelector?.SelectedObjects;
                if (worldSelected == null || worldSelected.Count == 0) return null;
                return new JsonObject
                {
                    ["source"] = "selected on the world map",
                    ["items"] = new JsonArray(worldSelected.Take(MaxListed).Select(o => (JsonNode)WorldObjectJson(o)).ToArray()),
                };
            }

            var selected = Find.Selector?.SelectedObjects;
            if (selected == null || selected.Count == 0) return null;
            var items = new JsonArray();
            foreach (object o in selected.Take(MaxListed))
            {
                if (o is Thing t) items.Add(ThingJson(t));
                else if (o is Zone z) items.Add(ZoneJson(z));
            }
            if (items.Count == 0) return null;
            var json = new JsonObject { ["source"] = "selected on the map", ["items"] = items };
            if (selected.Count > MaxListed) json["moreSelected"] = selected.Count - MaxListed;
            return json;
        }

        // ---- 4. what the mouse was last over ----

        static JsonObject HoverContext()
        {
            if (WorldRendererUtility.WorldRendered)
            {
                var under = Find.WorldSelector?.SelectableObjectsUnderMouse()?.Take(MaxListed).ToList();
                if (under == null || under.Count == 0) return null;
                return new JsonObject
                {
                    ["source"] = "under the mouse on the world map",
                    ["items"] = new JsonArray(under.Select(o => (JsonNode)WorldObjectJson(o)).ToArray()),
                    ["note"] = "The mouse position is wherever it was last in the game window.",
                };
            }

            Map map = Find.CurrentMap;
            if (map == null) return null;
            IntVec3 cell = UI.MouseCell();
            if (!cell.InBounds(map)) return null;
            var things = Selector.SelectableObjectsAt(cell, map).OfType<Thing>().Take(MaxListed).ToList();
            if (things.Count == 0) return null;
            return new JsonObject
            {
                ["source"] = "under the mouse on the map",
                ["items"] = new JsonArray(things.Select(t => (JsonNode)ThingJson(t)).ToArray()),
                ["note"] = "The mouse position is wherever it was last in the game window.",
            };
        }

        static JsonObject NoContext(string why)
        {
            bool vision = ArchoLinkMod.Settings != null && ArchoLinkMod.Settings.archotechVision;
            return new JsonObject
            {
                ["source"] = "none",
                ["message"] = (why ?? "Nothing is open, selected or under the mouse in the game.") + " " +
                              (vision
                                  ? "Call take_screenshot to see the screen, or ask the player what they mean."
                                  : "Ask the player what they mean. (Turning on Archotech Vision in the mod settings would let you call take_screenshot to see the screen.)"),
            };
        }

        // ---- describing things ----

        static JsonObject ThingJson(Thing thing)
        {
            if (thing is Pawn pawn) return PawnJson(pawn);
            return ItemJson(thing, thing.stackCount);
        }

        static JsonObject ItemJson(Thing thing, int count)
        {
            var json = new JsonObject
            {
                ["kind"] = thing.def.category == ThingCategory.Building ? "building" : "item",
                ["label"] = PlainText.Plain(thing.LabelCapNoCount),
                ["defName"] = thing.def.defName,
                ["stackCount"] = count,
            };
            if (thing.Stuff != null) json["material"] = PlainText.Plain(thing.Stuff.LabelCap);
            if (QualityUtility.TryGetQuality(thing, out QualityCategory quality)) json["quality"] = quality.GetLabel();
            if (thing.def.useHitPoints && thing.MaxHitPoints > 0)
            {
                json["hitPoints"] = thing.HitPoints;
                json["maxHitPoints"] = thing.MaxHitPoints;
                json["conditionPercent"] = (int)Math.Round(100.0 * thing.HitPoints / thing.MaxHitPoints);
            }
            if (thing is Apparel apparel && apparel.WornByCorpse) json["wornByCorpse"] = true;
            float value = thing.MarketValue;
            json["marketValueEach"] = Math.Round(value, 2);
            json["marketValueTotal"] = Math.Round(value * count, 2);
            return json;
        }

        static JsonObject PawnJson(Pawn pawn)
        {
            var json = new JsonObject
            {
                ["kind"] = pawn.RaceProps.Humanlike ? "person" : pawn.RaceProps.Animal ? "animal" : "pawn",
                ["name"] = ColonyTools.FullName(pawn),
                ["race"] = PlainText.Plain(pawn.def.LabelCap),
            };
            if (pawn.Faction != null) json["faction"] = PlainText.Plain(pawn.Faction.Name);
            if (pawn.IsColonist) json["colonist"] = true;
            if (pawn.IsPrisonerOfColony) json["prisoner"] = true;
            if (pawn.Dead) json["dead"] = true;
            else if (pawn.Downed) json["downed"] = true;
            string activity = pawn.Dead ? null : PlainText.Activity(pawn);
            if (!string.IsNullOrEmpty(activity)) json["doing"] = activity;
            json["summary"] = PlainText.Plain(pawn.KindLabel);
            if (pawn.IsColonist) json["moreInfo"] = "Call get_colonist_info for skills, mood, health and gear.";
            return json;
        }

        static JsonObject ZoneJson(Zone zone)
        {
            var json = new JsonObject
            {
                ["kind"] = "zone",
                ["label"] = PlainText.Plain(zone.label),
                ["cells"] = zone.Cells.Count,
            };
            var stored = zone.AllContainedThings.Where(t => t.def.category == ThingCategory.Item).ToList();
            if (stored.Count > 0)
            {
                json["itemStacks"] = stored.Count;
                json["topItems"] = new JsonArray(stored
                    .GroupBy(t => t.def)
                    .OrderByDescending(g => g.Sum(t => t.MarketValue * t.stackCount))
                    .Take(MaxListed)
                    .Select(g => (JsonNode)new JsonObject
                    {
                        ["label"] = PlainText.Plain(g.Key.LabelCap),
                        ["count"] = g.Sum(t => t.stackCount),
                        ["marketValueTotal"] = Math.Round(g.Sum(t => t.MarketValue * t.stackCount), 2),
                    })
                    .ToArray());
            }
            return json;
        }

        static JsonObject WorldObjectJson(WorldObject o)
        {
            var json = new JsonObject
            {
                ["kind"] = "world object",
                ["label"] = PlainText.Plain(o.LabelCap),
                ["type"] = PlainText.Plain(o.def?.LabelCap ?? o.GetType().Name),
            };
            if (o.Faction != null) json["faction"] = PlainText.Plain(o.Faction.Name);
            return json;
        }
    }
}
