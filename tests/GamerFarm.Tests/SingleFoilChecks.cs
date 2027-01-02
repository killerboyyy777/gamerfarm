using System.Text.Json;
using GamerFarm.Config;
using GamerFarm.Core;

/// <summary>
/// "Single foil cards too": default-off spare-items opt-in that lets the first foil of an unfinished foil badge be
/// sold or gemmed instead of sitting for months with no badge progress (e.g. a lone Winter Sale 2026 foil).
/// </summary>
static class SingleFoilChecks {
	private const uint SaleApp = 5612210;
	private static readonly DateTime Now = new(2027, 1, 2, 12, 0, 0, DateTimeKind.Utc);

	public static async Task RunAsync(Action<string, bool, string> check) {
		void Check(string name, bool ok, string detail = "") => check(name, ok, detail);

		Check("single foils: default off, under Foil cards too, in What counts as spare",
			!new BotConfig().SpareSingleFoils
			&& Settings.FindBot("SpareSingleFoils") is { Kind: SettingKind.Bool, Advanced: true, Group: "What counts as spare", ShowWhen: "SpareFoils=true" }
			&& Settings.FindBot("SpareSingleFoils")!.Tooltip.Contains("4 Feb 2027", StringComparison.Ordinal)
			&& SettingsCopy.CopiedAcross.Contains(nameof(BotConfig.SpareSingleFoils))
			&& !SettingsCopy.KeptAsTheyAre.Contains(nameof(BotConfig.SpareSingleFoils))
			&& !SettingsCopy.NeverCopied.Contains(nameof(BotConfig.SpareSingleFoils)));

		List<string> missing = [];
		string src = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm");

		foreach (string lang in new[] { "de", "es", "fr", "ja", "ko", "pl", "pt-BR", "ru", "tr", "zh-CN" }) {
			using JsonDocument pack = JsonDocument.Parse(File.ReadAllText(Path.Combine(src, "wwwroot", "lang", lang + ".json")));

			if (!pack.RootElement.GetProperty("settings").TryGetProperty("SpareSingleFoils", out JsonElement entry)
				|| string.IsNullOrWhiteSpace(entry.GetProperty("label").GetString())
				|| string.IsNullOrWhiteSpace(entry.GetProperty("tip").GetString())) {
				missing.Add(lang);
			}
		}

		Check("single foils: label and explanation translated in every language pack", missing.Count == 0, string.Join(", ", missing));

		SpareItem LoneFoil(ulong id = 40700000001, bool goo = true) =>
			new(id, SaleApp, SpareKind.FoilCard, "5612210-Snow Dragon (Foil)", "Snow Dragon (Foil)", true, true, 1, goo ? 2 : 0, 1);

		SparePlan Plan(SpareRules rules, bool foilBadgeDone = false, int cents = 85) =>
			Spare.Plan(new SpareInput {
				Items = [LoneFoil()],
				Badges = new SpareBadges([], foilBadgeDone ? new Dictionary<uint, int> { [SaleApp] = 1 } : []),
				Rules = rules,
				Received = _ => Now.AddDays(-30),
				Now = Now,
				Price = _ => new MarketPrice(cents, Now.AddMinutes(-1), cents, 100),
				Sack = null,
				GemValue = _ => 0
			});

		SpareRules Rules(bool single = false, bool foils = true, int keep = 0) => new() {
			On = true, Action = 0, Foils = foils, SingleFoils = single, KeepCopies = keep, MaxPriceCents = 5000, NewDays = 0
		};

		SparePlan off = Plan(Rules()), on = Plan(Rules(single: true));
		Check("single foils: off keeps the lone foil for the unstarted foil badge (existing contract)",
			off.Actions.Count == 0 && off.Decisions[0].Verdict == SpareVerdict.NotSpare);
		Check("single foils: on lets that lone 0.85 EUR foil be sold, just like a duplicate",
			on.Actions.Count == 1 && on.Actions[0].Verdict == SpareVerdict.Sell && on.Actions[0].PriceCents == 85,
			string.Join(",", on.Decisions.Select(static d => $"{d.Verdict}:{d.Why.ToEnglish()}")));

		Check("single foils: still respects keep count, foils off, finished badges and the price limit",
			Plan(Rules(single: true, keep: 1)).Actions.Count == 0
			&& Plan(Rules(single: true, foils: false)).Decisions[0].Verdict == SpareVerdict.Protected
			&& Plan(Rules(single: false), foilBadgeDone: true).Actions.Count == 1
			&& Plan(Rules(single: true), cents: 6000).Decisions[0].Verdict == SpareVerdict.OverLimit);

		string keeping = File.ReadAllText(Path.Combine(src, "Core", "Spare.cs"));
		Check("single foils: only the forced keep on unstarted foil badges is relaxed",
			keeping.Contains("return (done || r.SingleFoils ? r.KeepCopies : Math.Max(r.KeepCopies, 1), null);", StringComparison.Ordinal));
	}
}
