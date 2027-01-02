using System.Collections;
using System.Reflection;
using GamerFarm;

static void Check(string name, bool ok, string detail = "") => Checks.Check(name, ok, detail);

// Every temp folder and file the checks make goes in one folder of their own, looked at and deleted at the end.
TestTemp.Begin();

// Focused achievement/safety run: dotnet run -c Release -- --safety
if (args.Contains("--safety")) {
	await SafetyChecks.RunAsync(Check);
	await CoopOptInChecks.RunAsync(Check);
	List<string> leftFocused = await TestTemp.EndAsync();
	Check("temp: every check deletes the temp folders and files it made", leftFocused.Count == 0, string.Join(", ", leftFocused));
	Console.WriteLine(Checks.Fails == 0 ? "all passed" : $"{Checks.Fails} failed");
	return Checks.Fails;
}

// ── Rng.HumanMinutes ─────────────────────────────────────────────────────────
const int N = 200_000;
double sum = 0, below = 0, min = double.MaxValue, max = double.MinValue;
for (int i = 0; i < N; i++) {
	double m = Rng.HumanMinutes(2, 15).TotalMinutes;
	sum += m; min = Math.Min(min, m); max = Math.Max(max, m);
	if (m < 8.5) below++;
}
double mean = sum / N, share = below / N;
Check("2-15: never outside the window", min >= 2 && max <= 15, $"min {min:0.00}, max {max:0.00}");
Check("2-15: uses the whole window", min < 2.3 && max > 14.0, $"min {min:0.00}, max {max:0.00}");
Check("2-15: leans early - mean ~7.42 (a flat pick would be 8.5)", Math.Abs(mean - 7.4167) < 0.05, $"mean {mean:0.000}");
Check("2-15: ~2/3 land in the first half", Math.Abs(share - 0.6667) < 0.01, $"{share:P1}");
Check("5-5: exactly 5", Rng.HumanMinutes(5, 5) == TimeSpan.FromMinutes(5));
Check("0-0: instant", Rng.HumanMinutes(0, 0) == TimeSpan.Zero);
bool negOk = true, invOk = true;
for (int i = 0; i < 10_000; i++) {
	TimeSpan a = Rng.HumanMinutes(-3, 2); if (a < TimeSpan.Zero || a > TimeSpan.FromMinutes(2)) negOk = false;
	if (Rng.HumanMinutes(10, 3) != TimeSpan.FromMinutes(10)) invOk = false;
}
Check("-3..2: clamped to 0..2", negOk);
Check("10..3 (longest below shortest): treated as 10", invOk);

// ── ReactionQueue<int> ───────────────────────────────────────────────────────
Type open = typeof(Rng).Assembly.GetType("GamerFarm.Core.ReactionQueue`1")!;
Type qt = open.MakeGenericType(typeof(int));
object q = Activator.CreateInstance(qt, nonPublic: true)!;
object? Call(string name, params object?[] args) => qt.GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!.Invoke(q, args);
T Get<T>(string prop) => (T) qt.GetProperty(prop)!.GetValue(q)!;
List<int> DueAt(DateTime at) => ((IEnumerable) Call("Due", at)!).Cast<int>().ToList();

DateTime t0 = new(2026, 9, 27, 12, 0, 0, DateTimeKind.Utc);
Func<TimeSpan> five = () => TimeSpan.FromMinutes(5), three = () => TimeSpan.FromMinutes(3);

Check("Add queues on hold", (bool) Call("Add", 1, null)! && Get<bool>("AnyHeld") && qt.GetProperty("Next")!.GetValue(q) == null);
Check("held: nothing is ever due", DueAt(t0.AddYears(1)).Count == 0);
var armed = ((IEnumerable) Call("Arm", t0, five)!).Cast<object>().ToList();
Check("Arm gives the held item its wait from now", armed.Count == 1 && (DateTime?) Call("DueOf", 1) == t0.AddMinutes(5) && !Get<bool>("AnyHeld"));
Check("not due before its wait runs out", DueAt(t0.AddMinutes(4)).Count == 0);
Check("due once it does", DueAt(t0.AddMinutes(5)).SequenceEqual([1]));
Check("Add of a queued item is refused, wait kept", !(bool) Call("Add", 1, t0)! && (DateTime?) Call("DueOf", 1) == t0.AddMinutes(5));
Call("Add", 2, t0.AddMinutes(1));
Check("Next is the soonest wait", (DateTime?) qt.GetProperty("Next")!.GetValue(q) == t0.AddMinutes(1));
Check("Due lists soonest first", DueAt(t0.AddMinutes(10)).SequenceEqual([2, 1]));
Call("Hold");
Check("asleep: everything back on hold, nothing due", Get<bool>("AnyHeld") && DueAt(t0.AddYears(1)).Count == 0);
DateTime woke = t0.AddHours(9);
var rearmed = ((IEnumerable) Call("Arm", woke, three)!).Cast<object>().ToList();
Check("woke: each gets a fresh wait from waking, not the old one", rearmed.Count == 2
	&& (DateTime?) Call("DueOf", 1) == woke.AddMinutes(3) && (DateTime?) Call("DueOf", 2) == woke.AddMinutes(3));
Check("woke: nothing fires the moment it's up", DueAt(woke).Count == 0);
Call("RetainOnly", new List<int> { 2 });
Check("RetainOnly drops what's gone", !(bool) Call("Contains", 1)! && (bool) Call("Contains", 2)! && Get<int>("Count") == 1);
Call("Remove", 2);
Check("Remove empties it", Get<int>("Count") == 0 && qt.GetProperty("Next")!.GetValue(q) == null);

// ── Gifts: telling a gifted game from a trial, against the live store ────────
Type gifts = typeof(Rng).Assembly.GetType("GamerFarm.Modules.Gifts")!;
const BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Static;
async Task<(bool? Game, string Name)> WhatIs(uint package, CancellationToken ct = default)
	=> await (Task<(bool?, string)>) gifts.GetMethod("WhatIsAsync", Priv)!.Invoke(null, [package, "tests", ct])!;

var steep = await WhatIs(142186);
Check("Steep (142186, priced) is a gifted game", steep == (true, "Steep"), $"{steep}");
var riders = await WhatIs(821602);
Check("Riders Republic (821602, priced) is a gifted game", riders == (true, "Riders Republic"), $"{riders}");
var missing = await WhatIs(1);
Check("a package the store doesn't sell is a definite trial, not 'unsure'", missing == (false, ""), $"{missing}");
var none = await WhatIs(0);
Check("no package named: taken as it arrived", none == (false, ""), $"{none}");

bool threw = false;
try { await WhatIs(142186, new CancellationToken(true)); } catch (OperationCanceledException) { threw = true; }
Check("our own cancellation still gets through", threw);

var trial = (System.Text.RegularExpressions.Regex) gifts.GetMethod("TrialName", Priv)!.Invoke(null, null)!;
string[] trials = ["Left 4 Dead 2 Guest Pass", "The Crew 2 - Free Trial", "Free Weekend", "Portal 2 Demo", "XYZ trial"];
string[] games = ["Trials Rising", "Trials Fusion", "Demolish & Build 2018", "Steep", "Guest Of Honour Pass"];
Check("trial names are recognised", trials.All(trial.IsMatch), string.Join(" | ", trials.Where(n => !trial.IsMatch(n))));
Check("games that only look like trials aren't", !games.Any(trial.IsMatch), string.Join(" | ", games.Where(n => trial.IsMatch(n))));

MethodInfo gap = gifts.GetMethod("RetryGap", Priv)!;
int[] gaps = [.. Enumerable.Range(1, 8).Select(n => (int) ((TimeSpan) gap.Invoke(null, [n])!).TotalMinutes)];
Check("store retries back off 2,4,8,16,32 then hourly", gaps.SequenceEqual([2, 4, 8, 16, 32, 60, 60, 60]), string.Join(",", gaps));

// ── Card farming estimate ────────────────────────────────────────────────────
Check("Rough: 45m / 2h30m / 9h / 3d4h", Fmt.Rough(45) == "45m" && Fmt.Rough(150) == "2h30m" && Fmt.Rough(540) == "9h" && Fmt.Rough(76 * 60) == "3d4h",
	$"{Fmt.Rough(45)} {Fmt.Rough(150)} {Fmt.Rough(540)} {Fmt.Rough(76 * 60)}");
Type paceT = typeof(Rng).Assembly.GetType("GamerFarm.Modules.CardPace")!;
string who = "harness-" + Guid.NewGuid().ToString("N")[..6];
object pace = Activator.CreateInstance(paceT, [who])!;
var queue = new List<GamerFarm.Modules.FarmTarget> {
	new() { AppId = 1, CardsRemaining = 5, HoursPlayed = 9 },
	new() { AppId = 2, CardsRemaining = 3, HoursPlayed = 5 },
	new() { AppId = 3, CardsRemaining = 2, HoursPlayed = 1.2f },
};
int Est() => (int) paceT.GetMethod("EstimateMinutes")!.Invoke(pace, [queue, 2f])!;
Check("fresh account: Steam's 30m a card + playtime still to build", Est() == (10 * 30) + 48, $"{Est()}");
paceT.GetMethod("Dropped")!.Invoke(pace, [1u, TimeSpan.FromMinutes(60), 1]);
Check("a timed drop teaches that game's pace, and the account's", Est() == (5 * 60) + (5 * 60) + 48, $"{Est()}");
paceT.GetMethod("Dropped")!.Invoke(pace, [2u, TimeSpan.FromMinutes(2), 1]);
Check("an impossible 2-minute drop is ignored", Est() == (5 * 60) + (5 * 60) + 48, $"{Est()}");
object reread = Activator.CreateInstance(paceT, [who])!;
Check("the account pace survives a restart", (double) paceT.GetProperty("Minutes")!.GetValue(reread)! == 60 && (bool) paceT.GetProperty("Learned")!.GetValue(reread)!);

// ── Fair swap: our own rule ──────────────────────────────────────────────────
Type fs = typeof(Rng).Assembly.GetType("GamerFarm.Modules.FairSwap")!;
Type cardT = fs.GetNestedType("Card", BindingFlags.NonPublic)!;
object Card(uint game, ulong cls) => Activator.CreateInstance(cardT, [game, cls])!;
object CardList(params object[] cards) { var l = (IList) Activator.CreateInstance(typeof(List<>).MakeGenericType(cardT))!; foreach (var c in cards) l.Add(c); return l; }
object Holdings(params (uint g, ulong c, int n)[] h) { var d = (IDictionary) Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(cardT, typeof(int)))!; foreach (var (g, c, n) in h) d[Card(g, c)] = n; return d; }
bool Fair(object give, object get, object ours) { var r = fs.GetMethod("Judge", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [give, get, ours])!; return (bool) r.GetType().GetField("Item1")!.GetValue(r)!; }
Check("swap: 3 of A, 0 of B -> give A for B is fair", Fair(CardList(Card(1, 10)), CardList(Card(1, 20)), Holdings((1, 10, 3))));
Check("swap: two full sets (A2 B2) -> A for B is refused", !Fair(CardList(Card(1, 10)), CardList(Card(1, 20)), Holdings((1, 10, 2), (1, 20, 2))));
Check("swap: giving the last copy is refused", !Fair(CardList(Card(1, 10)), CardList(Card(1, 20)), Holdings((1, 10, 1))));
Check("swap: 2 for 1 is refused", !Fair(CardList(Card(1, 10), Card(1, 11)), CardList(Card(1, 20)), Holdings((1, 10, 5), (1, 11, 5))));
Check("swap: one-for-one per game across two games is fair", Fair(CardList(Card(1, 10), Card(2, 30)), CardList(Card(1, 20), Card(2, 40)), Holdings((1, 10, 3), (2, 30, 2))));
Check("swap: asking for a card we don't hold is refused", !Fair(CardList(Card(1, 99)), CardList(Card(1, 20)), Holdings((1, 10, 3))));
Check("swap: 3,1 -> 2,2 evens out and is fair", Fair(CardList(Card(1, 10)), CardList(Card(1, 20)), Holdings((1, 10, 3), (1, 20, 1))));

// ── Booster page reader ──────────────────────────────────────────────────────
Type boost = typeof(Rng).Assembly.GetType("GamerFarm.Modules.Boosters")!;
object? Parse(string html) => boost.GetMethod("ParsePage", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [html]);
string page = "<script>\r\n\tCBoosterCreatorPage.Init(\r\n\t\t[{\"appid\":730,\"name\":\"Counter-Strike (2), \\\"Global\\\"\",\"series\":1,\"price\":\"400\",\"unavailable\":false},{\"appid\":440,\"name\":\"Team Fortress 2\",\"series\":1,\"price\":\"520\",\"unavailable\":true,\"available_at_time\":\"Sep 28 @ 3:45pm\"}],\r\n\t\tparseFloat( \"1234\" ),\r\n\t\tparseFloat( \"1000\" ),\r\n\t\tparseFloat( \"234\" )\r\n\t);\r\n</script>";
object? parsed = Parse(page);
uint Prop(object o, string n) => (uint) o.GetType().GetProperty(n)!.GetValue(o)!;
Check("booster page: gems read", parsed != null && Prop(parsed, "Gems") == 1234 && Prop(parsed, "TradableGems") == 1000 && Prop(parsed, "UntradableGems") == 234);
var offers = parsed == null ? null : (IDictionary) parsed.GetType().GetProperty("Offers")!.GetValue(parsed)!;
Check("booster page: both games, name with commas and brackets intact", offers is { Count: 2 }
	&& (string) offers[730u]!.GetType().GetProperty("Name")!.GetValue(offers[730u])! == "Counter-Strike (2), \"Global\""
	&& (bool) offers[440u]!.GetType().GetProperty("Unavailable")!.GetValue(offers[440u])!);
Check("booster page: not the page -> null", Parse("<html>An error was encountered while processing your request</html>") == null);

// ── Free games from Steam's own store search (live) ──────────────────────────
Type fg = typeof(Rng).Assembly.GetType("GamerFarm.Modules.FreeGames")!;
// Live, so up to three tries a few seconds apart: one blank answer from the store isn't a broken reader.
List<string> giveaways = [];
for (int attempt = 0; (attempt < 3) && (giveaways.Count == 0); attempt++) {
	if (attempt > 0) {
		await Task.Delay(5000);
		fg.GetField("_giveaways", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, (DateTime.MinValue, new List<string>()));   // not the cached empty answer
	}
	giveaways = await (Task<List<string>>) fg.GetMethod("StoreGiveawaysAsync", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [CancellationToken.None])!;
}
// How many the store itself says it has - giveaways come and go, and "none right now" read as none is right.
int storeHas = -1;
try {
	using HttpClient web = new() { Timeout = TimeSpan.FromSeconds(20) };
	string search = await web.GetStringAsync("https://store.steampowered.com/search/results/?maxprice=free&specials=1&infinite=1&count=50&l=english");
	storeHas = System.Text.Json.JsonDocument.Parse(search).RootElement.GetProperty("total_count").GetInt32();
} catch (Exception) {
	// the store didn't answer - judged on what the reader found
}
Check("store search: reads what the store is giving away", storeHas == 0
	? giveaways.Count == 0
	: giveaways.Count > 0 && giveaways.All(t => t.StartsWith("g/") || t.StartsWith("s/")),
	storeHas == 0 ? "the store has no giveaways right now" : string.Join(", ", giveaways));
uint steepFree = await (Task<uint>) fg.GetMethod("FreeSubAsync", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [460920u, CancellationToken.None])!;
Check("store: a normal paid game has no free package", steepFree == 0, $"{steepFree}");

Checks.Block001();

// ── Level XP ─────────────────────────────────────────────────────────────────
Check("xp: level 10 = 1000, 11 = 1200, 70 = 28000, 71 = 28800, 72 = 29600",
	GamerFarm.Core.LevelPlanner.XpFor(10) == 1000 && GamerFarm.Core.LevelPlanner.XpFor(11) == 1200 && GamerFarm.Core.LevelPlanner.XpFor(70) == 28000
	&& GamerFarm.Core.LevelPlanner.XpFor(71) == 28800 && GamerFarm.Core.LevelPlanner.XpFor(72) == 29600);

// ── Market fees ──────────────────────────────────────────────────────────────
Check("fees: 100 received costs the buyer 115; 1 costs 3", GamerFarm.Core.Seller.FeesFor(100) == 15 && GamerFarm.Core.Seller.FeesFor(1) == 2);
Check("fees: buyer 3 -> 1, 10 -> 8, 115 -> 100, 2 -> 0", GamerFarm.Core.Seller.ReceiveFor(3) == 1 && GamerFarm.Core.Seller.ReceiveFor(10) == 8
	&& GamerFarm.Core.Seller.ReceiveFor(115) == 100 && GamerFarm.Core.Seller.ReceiveFor(2) == 0);
Check("undercut: a cent under, never below 3", GamerFarm.Core.Seller.UndercutFor(10) == 9 && GamerFarm.Core.Seller.UndercutFor(4) == 3 && GamerFarm.Core.Seller.UndercutFor(3) == 3);

// ── Own-fleet matching ───────────────────────────────────────────────────────
{
	var ba = new GamerFarm.Core.Bot("ma", new GamerFarm.Config.BotConfig());
	var bb = new GamerFarm.Core.Bot("mb", new GamerFarm.Config.BotConfig());
	var bc = new GamerFarm.Core.Bot("mc", new GamerFarm.Config.BotConfig());
	ulong nextAsset = 1000;
	List<GamerFarm.Core.Looting.Item> Cards(params (uint game, ulong cls, int n, bool tradable)[] h) {
		List<GamerFarm.Core.Looting.Item> l = [];
		foreach (var (g, c, n, t) in h) for (int i = 0; i < n; i++) l.Add(new GamerFarm.Core.Looting.Item(nextAsset++, c, 0, 1, "G Trading Card", "Card " + c, 753, 6, g, t));
		return l;
	}
	List<GamerFarm.Core.Matching.Swap> Plan(Dictionary<GamerFarm.Core.Bot, List<GamerFarm.Core.Looting.Item>> inv, HashSet<ulong>? busy = null) => GamerFarm.Core.Matching.Plan(inv, busy);

	var s1 = Plan(new() { [ba] = Cards((1, 10, 3, true)), [bb] = Cards((1, 20, 3, true)) });
	Check("match: 3 A vs 3 B -> one card each way, then even", s1.Count == 1 && s1[0].Give.Count == 1 && s1[0].Give[0].Item.ClassId == 10 && s1[0].Take[0].Item.ClassId == 20, $"{s1.Count} {s1.FirstOrDefault()?.Give.Count}");

	var inv2 = new Dictionary<GamerFarm.Core.Bot, List<GamerFarm.Core.Looting.Item>> { [ba] = Cards((1, 10, 3, true)), [bb] = Cards((1, 20, 3, true)) };
	var s2 = Plan(inv2, [.. inv2[ba].Select(static i => i.AssetId)]);
	Check("match: cards already on an offer are never planned", s2.Count == 0);

	var inv3 = new Dictionary<GamerFarm.Core.Bot, List<GamerFarm.Core.Looting.Item>> { [ba] = Cards((1, 10, 4, true)), [bb] = Cards((1, 20, 3, true)), [bc] = Cards((1, 30, 3, true)) };
	var p3 = GamerFarm.Core.Matching.PlanAll(inv3);
	var used = p3.Swaps.SelectMany(static s => s.Give.Concat(s.Take)).Select(static m => m.Item.AssetId).ToList();
	Check("match: each account in at most one swap per run, the rest deferred", p3.Swaps.Count == 1 && p3.Deferred >= 1 && used.Count == used.Distinct().Count(), $"{p3.Swaps.Count} swaps, {p3.Deferred} deferred");
	var p3b = GamerFarm.Core.Matching.PlanAll(inv3, null, new HashSet<(GamerFarm.Core.Bot, GamerFarm.Core.Bot)> { (ba, bb), (bb, ba) });
	Check("match: a pair with an offer already out is skipped", p3b.Swaps.All(s => !((s.From == ba && s.To == bb) || (s.From == bb && s.To == ba))) && p3b.Swaps.Count == 1, $"{p3b.Swaps.Count}");
	var s7 = Plan(new() { [ba] = Cards((1, 10, 3, true), (2, 40, 3, true)), [bb] = Cards((1, 20, 3, true), (2, 50, 3, true)) });
	Check("match: two games in one swap, each judged on its own", s7.Count == 1 && s7[0].Give.Select(m => m.Item.Game).Distinct().Count() == 2, $"{s7.FirstOrDefault()?.Give.Count}");

	var s4 = Plan(new() { [ba] = Cards((1, 10, 3, true)), [bb] = Cards((1, 20, 3, true), (1, 10, 2, false)) });
	Check("match: untradable copies count as held (B's 2 untradable A block the swap)", s4.Count == 0);

	var s5 = Plan(new() { [ba] = Cards((1, 10, 3, true)), [bb] = Cards((2, 20, 3, true)) });
	Check("match: never across games", s5.Count == 0);

	var s6 = Plan(new() { [ba] = Cards((1, 10, 6, true), (1, 11, 5, true)), [bb] = Cards((1, 20, 6, true), (1, 21, 5, true)) });
	bool bothFair = s6.All(s => Fair(CardList([.. s.Give.Select(m => Card(m.Item.Game, m.Item.ClassId))]), CardList([.. s.Take.Select(m => Card(m.Item.Game, m.Item.ClassId))]), Holdings((1, 10, 6), (1, 11, 5)))
		&& Fair(CardList([.. s.Take.Select(m => Card(m.Item.Game, m.Item.ClassId))]), CardList([.. s.Give.Select(m => Card(m.Item.Game, m.Item.ClassId))]), Holdings((1, 20, 6), (1, 21, 5))));
	Check("match: a many-card offer passes both sides' own fair-swap check", s6.Count == 1 && s6[0].Give.Count > 1 && bothFair, $"{s6.FirstOrDefault()?.Give.Count} fair={bothFair}");
}

// ── Trade offers from Steam's API ────────────────────────────────────────────
{
	Type to = typeof(Rng).Assembly.GetType("GamerFarm.Core.TradeOffers")!;
	string json = """{"response":{"trade_offers_received":[{"tradeofferid":"555","accountid_other":4000000001,"trade_offer_state":2,"is_our_offer":false,"escrow_end_date":0,"items_to_give":[{"appid":753,"contextid":"6","assetid":"77","classid":"10","instanceid":"0","amount":"1"}],"items_to_receive":[{"appid":753,"contextid":"6","assetid":"88","classid":"20","instanceid":"0","amount":"1"}]},{"tradeofferid":"556","accountid_other":1,"trade_offer_state":2,"is_our_offer":false,"escrow_end_date":1790000000,"items_to_receive":[{"appid":730,"contextid":"2","assetid":"9","classid":"99","instanceid":"0","amount":"1"}]}],"descriptions":[{"classid":"10","instanceid":"0","type":"Game Trading Card","name":"Alpha","market_fee_app":"440"},{"classid":"20","instanceid":"0","type":"Game Trading Card","name":"Beta","market_fee_app":"440"}]}}""";
	using var doc = System.Text.Json.JsonDocument.Parse(json);
	var resp = doc.RootElement.GetProperty("response");
	var descs = to.GetMethod("Descriptions", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [resp])!;
	var read = to.GetMethod("Read", BindingFlags.NonPublic | BindingFlags.Static)!;
	var list = resp.GetProperty("trade_offers_received").EnumerateArray().Select(e => (GamerFarm.Core.TradeOffers.Offer?) read.Invoke(null, [e, descs])).ToList();
	var o1 = list[0]!; var o2 = list[1]!;
	Check("offers: partner comes from the account id (vanity URLs don't matter)", o1.Partner == 76561201960265729UL, $"{o1.Partner}");
	Check("offers: both sides, with each card's game", o1.Giving.Count == 1 && o1.Receiving.Count == 1 && o1.Giving[0].Game == 440 && o1.Receiving[0].Described && o1.Giving[0].AssetId == 77);
	Check("offers: a trade hold is seen; an undescribed item is marked unknown", o2.HoldUntil != null && o2.IsPureDonation && !o2.Receiving[0].Described);
	var cardsOf = fs.GetMethod("CardsOf", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [o1]);
	Check("offers: an all-card offer reads as cards for the swap check", cardsOf != null);
}

Checks.Block002();

Checks.Block003();

Checks.Block004();

Checks.Block005();

Checks.Block006();

// Optional: NOCAT_BANPAGES=<folder of saved prof_<steamid>.html pages> parses whole real profile pages too.
if (Environment.GetEnvironmentVariable("NOCAT_BANPAGES") is { Length: > 0 } banPages && Directory.Exists(banPages)) {
	foreach (string f in Directory.GetFiles(banPages, "prof_*.html")) {
		Console.WriteLine($"      real page {Path.GetFileName(f)}: {GamerFarm.Modules.BanWatch.ParseProfile(File.ReadAllText(f))}");
	}
}

Checks.Block007();

Checks.Block008();

// ── commands: aliases reach the right command, nothing claims a word twice ─────────────────────────────────
{
	string? Canon(string w) => GamerFarm.Commands.Resolve(w)?.Name;
	Check("commands: 'delete' is remove (so the confirm guards catch it)", Canon("delete") == "remove");
	Check("commands: 'quit' and 'q' are exit", Canon("quit") == "exit" && Canon("q") == "exit");
	Check("commands: 'wakeup' and 'skipsleep' are wake", Canon("wakeup") == "wake" && Canon("skipsleep") == "wake");
	Check("commands: 'bots' is status", Canon("bots") == "status");
	Check("commands: 'boost' and 'key' no longer reach hunt/redeem", Canon("boost") == null && Canon("key") == null);
	Check("commands: farm and transfer are gone", Canon("farm") == null && Canon("transfer") == null);

	List<string> words = [.. GamerFarm.Commands.All.SelectMany(static c => $"{c.Aliases}|{c.HiddenAliases}".Split('|', StringSplitOptions.RemoveEmptyEntries).Prepend(c.Name)).Select(static w => w.ToLowerInvariant())];
	List<string> twice = [.. words.GroupBy(static w => w).Where(static g => g.Count() > 1).Select(static g => g.Key)];
	Check("commands: no word reaches two commands", twice.Count == 0, string.Join(", ", twice));

	// ── 2.0.8 sendswap (PR #10): the request ──
	string? badJson = GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"6","id":"123"}],"want":[{"app":753,"context":6,"id":456}]}""", out var giveAssets, out var wantAssets);
	Check("sendswap: assets are read from numbers or strings, on either side",
		(badJson == null) && (giveAssets.Count == 1) && (giveAssets[0].AssetId == 123) && (wantAssets.Count == 1) && (wantAssets[0].AssetId == 456), badJson ?? "");
	string ssMany = string.Join(",", Enumerable.Range(1, 26).Select(static i => $$"""{"app":753,"context":"6","id":"{{i}}"}"""));
	string ssManyWant = string.Join(",", Enumerable.Range(101, 26).Select(static i => $$"""{"app":753,"context":"6","id":"{{i}}"}"""));
	Check("sendswap: no cards to give, bad JSON, a missing context and too ssMany assets are refused",
		GamerFarm.Commands.ParseSwapAssets("""{"give":[]}""", out _, out _) != null
		&& GamerFarm.Commands.ParseSwapAssets("<html>", out _, out _) != null
		&& GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"id":"1"}]}""", out _, out _) != null
		&& (GamerFarm.Commands.ParseSwapAssets("{\"give\":[" + ssMany + "],\"want\":[" + ssManyWant + "]}", out _, out _)?.Contains("25", StringComparison.Ordinal) == true));
	Check("sendswap: a swap needs both sides, no duplicate assets",
		GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"6","id":"1"}]}""", out _, out _) != null
		&& GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"6","id":"1"},{"app":753,"context":"6","id":"1"}],"want":[{"app":753,"context":"6","id":"2"},{"app":753,"context":"6","id":"3"}]}""", out _, out _) != null);
	Check("sendswap: normal trading cards only - a foil, another app or another context is refused, on either side",
		(GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"6","id":"1","foil":true}],"want":[{"app":753,"context":"6","id":"2"}]}""", out _, out _)?.Contains("foil", StringComparison.Ordinal) == true)
		&& GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"6","id":"1"}],"want":[{"app":753,"context":"6","id":"2","foil":true}]}""", out _, out _) != null
		&& GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"6","id":"1"}],"want":[{"app":730,"context":"2","id":"2"}]}""", out _, out _) != null
		&& GamerFarm.Commands.ParseSwapAssets("""{"give":[{"app":753,"context":"7","id":"1"}],"want":[{"app":753,"context":"6","id":"2"}]}""", out _, out _) != null);
	Check("sendswap: listed with help, refused from gamer.mom and Steam chat, like the other send commands",
		GamerFarm.Commands.All.Any(c => (c.Name == "sendswap") && c.Help.Contains("SteamID64", StringComparison.Ordinal))
		&& !GamerFarm.Web.FarmWeb.CommandAllowed(null, "sendswap main 76561198000000000 token {}")
		&& GamerFarm.Commands.SteamChatRefuses("sendswap"));
	string sendswapLine = "sendswap main 76561198000000000 AbCD12 {\"give\":[{\"app\":753,\"context\":\"6\",\"id\":\"1\"}],\"want\":[{\"app\":753,\"context\":\"6\",\"id\":\"2\"}]}";
	string sendswapLog = GamerFarm.Commands.LineForLog(sendswapLine);
	Check("sendswap: the trade token is masked in the log, the SteamID64 is not",
		sendswapLog.Contains("***", StringComparison.Ordinal) && sendswapLog.Contains("AbCD12", StringComparison.Ordinal) == false && sendswapLog.Contains("76561198000000000", StringComparison.Ordinal), sendswapLog);
	string ssSource = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", "Commands.SendSwap.cs")).Replace("\r\n", "\n");
	Check("sendswap: a full command line finds the compact JSON argument, not the token",
		GamerFarm.Commands.ParseSwapAssets(GamerFarm.Commands.Tail(sendswapLine, 4), out var lineGive, out var lineWant) == null
		&& lineGive.Count == 1 && lineWant.Count == 1
		&& GamerFarm.Commands.ParseSwapAssets(GamerFarm.Commands.Tail(sendswapLine, 3), out _, out _) != null
		&& ssSource.Contains("ParseSwapAssets(Tail(line, 4)", StringComparison.Ordinal));

	// ── rule 1: off unless the account allows it; rule 2: never in human mode ──
	GamerFarm.Config.SettingDef? ssDef = GamerFarm.Config.Settings.FindBot("AddonSendSwaps");
	Check("sendswap rule 1: 'Let add-ons send card swaps to other people' is a per-account switch, off by default, under Trades (Show advanced)",
		!new GamerFarm.Config.BotConfig().AddonSendSwaps
		&& ssDef is { Kind: GamerFarm.Config.SettingKind.Bool, Advanced: true, Section: GamerFarm.Config.Settings.SecTrading, Label: "Let add-ons send card swaps to other people" }
		&& GamerFarm.Core.SettingsCopy.KeptAsTheyAre.Contains("AddonSendSwaps"));
	// 2.1.3: shown in human mode too - an add-on the owner said yes to may swap from there, and the switch has to be reachable.
	Check("sendswap rule 2 (2.1.3): the switch shows in human mode too, and says only an add-on you said yes to swaps from there",
		ssDef is { Mode: "any" } && ssDef.Tooltip.Contains("On a human-mode account only for an add-on you said yes to", StringComparison.Ordinal));
	var ssOffCfg = new GamerFarm.Config.BotConfig();
	var ssOnCfg = new GamerFarm.Config.BotConfig { AddonSendSwaps = true };
	var ssHumanCfg = new GamerFarm.Config.BotConfig { AddonSendSwaps = true, LegitMode = true };
	string? ssOffWhy = GamerFarm.Commands.SendSwapRefused("swapoff", ssOffCfg), ssHumanWhy = GamerFarm.Commands.SendSwapRefused("swaphuman", ssHumanCfg);
	Check("sendswap rule 1: with the switch off it refuses, naming the switch", ssOffWhy?.Contains("Let add-ons send card swaps to other people", StringComparison.Ordinal) == true, ssOffWhy ?? "null");
	Check("sendswap rule 2: a human-mode account refuses even with the switch on, and says why", ssHumanWhy?.Contains("human mode", StringComparison.Ordinal) == true, ssHumanWhy ?? "null");
	Check("sendswap rules 1+2: a robot account with the switch on may", GamerFarm.Commands.SendSwapRefused("swapon", ssOnCfg) == null);
	Check("sendswap rules 1+2: checked first, before the request or the account's sign-in is looked at",
		ssSource.IndexOf("SendSwapRefused(bot.Name, bot.Cfg, trust)", StringComparison.Ordinal) is int ssGateAt and > 0
		&& (ssGateAt < ssSource.IndexOf("ParseSwapAssets(Tail(line, 4)", StringComparison.Ordinal))
		&& (ssGateAt < ssSource.IndexOf("bot.IsOnline", StringComparison.Ordinal)));

	// ── 2.1.3 (PR #12): add-ons that can send trade offers - read from the file, asked about before they're switched on ──
	static string SsSrc(string rel) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", rel)).Replace("\r\n", "\n");
	static byte[] SsProbe(string text) {
		var ab = new System.Reflection.Emit.PersistedAssemblyBuilder(new System.Reflection.AssemblyName("TradeProbe" + Guid.NewGuid().ToString("N")), typeof(object).Assembly);
		var mb = ab.DefineDynamicModule("TradeProbe");
		var tb = mb.DefineType("Probe", System.Reflection.TypeAttributes.Public | System.Reflection.TypeAttributes.Class);
		var go = tb.DefineMethod("Go", System.Reflection.MethodAttributes.Public | System.Reflection.MethodAttributes.Static, typeof(string), Type.EmptyTypes);
		var il = go.GetILGenerator();
		il.Emit(System.Reflection.Emit.OpCodes.Ldstr, text);
		il.Emit(System.Reflection.Emit.OpCodes.Ret);
		tb.CreateType();
		using var ms = new MemoryStream();
		ab.Save(ms);
		return ms.ToArray();
	}
	byte[] ssTrader = SsProbe("sendswap {0} 76561198000000000 tok {\"give\":[],\"want\":[]}");
	byte[] ssQuiet = SsProbe("status all");
	Check("trade scan: an add-on whose code runs 'sendswap' can send trades; one that doesn't, can't; a file that isn't .NET can't",
		GamerFarm.Plugins.TradeScan.CanSendTrades(ssTrader) && !GamerFarm.Plugins.TradeScan.CanSendTrades(ssQuiet)
		&& !GamerFarm.Plugins.TradeScan.CanSendTrades(System.Text.Encoding.UTF8.GetBytes("pretend add-on")) && !GamerFarm.Plugins.TradeScan.CanSendTrades([]));
	string ssR4r = typeof(GamerFarm.Addons.Rep4Rep.Rep4RepAddon).Assembly.Location;
	string ssR4rShipped = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "addons", "rep4rep", "bin", "Release", "net10.0", "gamerfarm.rep4rep.dll");
	Check("trade scan: the rep4rep add-on sends no trade offers - no question when it's installed or switched on, and none for installs already there",
		!GamerFarm.Plugins.TradeScan.OfFile(ssR4r).CanTrade && (GamerFarm.Plugins.TradeScan.OfFile(ssR4r).Hash.Length == 64)
		&& (!File.Exists(ssR4rShipped) || !GamerFarm.Plugins.TradeScan.OfFile(ssR4rShipped).CanTrade), ssR4r);
	Check("trade scan: the warning says plainly what it does - by itself, human mode, less like a person, at risk",
		GamerFarm.Plugins.TradeScan.Warning("Matcher").ToEnglish() == "Matcher can send trade offers from your accounts by itself, including accounts in human mode, which makes them act less like a person and can put them at risk. Enable it anyway?"
		&& GamerFarm.Plugins.TradeScan.IsWarning(GamerFarm.Plugins.TradeScan.Warning("x")) && !GamerFarm.Plugins.TradeScan.IsWarning(new GamerFarm.Core.Said("x")));

	var ssYes = new GamerFarm.Plugins.PluginHost.Trust("Matcher", true, true);
	var ssNo = new GamerFarm.Plugins.PluginHost.Trust("Matcher", true, false);
	var ssPlain = new GamerFarm.Plugins.PluginHost.Trust("Tally", false, false);
	string? ssNoWhy = GamerFarm.Commands.SendSwapRefused("swaprobot", ssOnCfg, ssNo);
	Check("sendswap (2.1.3): an add-on that can send trades but wasn't said yes to sends none - not even from a robot account - and says where to answer",
		ssNoWhy?.Contains("until you say yes", StringComparison.Ordinal) == true && ssNoWhy.Contains("plugins confirm Matcher", StringComparison.Ordinal)
		&& (GamerFarm.Commands.SendSwapRefused("swaphuman", ssHumanCfg, ssNo) != null), ssNoWhy ?? "null");
	Check("sendswap (2.1.3): from a human-mode account only for an add-on said yes to - typed by hand or a scan-clean add-on: refused",
		(GamerFarm.Commands.SendSwapRefused("swaphuman", ssHumanCfg, ssYes) == null)
		&& (GamerFarm.Commands.SendSwapRefused("swaphuman", ssHumanCfg) is { } typed && typed.Contains("human mode", StringComparison.Ordinal))
		&& (GamerFarm.Commands.SendSwapRefused("swaphuman", ssHumanCfg, ssPlain) is { } plain && plain.Contains("human mode", StringComparison.Ordinal)));
	Check("sendswap (2.1.3): robots unchanged - the switch on lets it, typed or from an add-on that sends no trades; off refuses; a yes doesn't lift the switch",
		(GamerFarm.Commands.SendSwapRefused("swapon", ssOnCfg) == null) && (GamerFarm.Commands.SendSwapRefused("swapon", ssOnCfg, ssPlain) == null)
		&& (GamerFarm.Commands.SendSwapRefused("swapon", ssOnCfg, ssYes) == null)
		&& (GamerFarm.Commands.SendSwapRefused("swapoff", ssOffCfg, ssYes)?.Contains("Let add-ons send card swaps to other people", StringComparison.Ordinal) == true)
		&& (GamerFarm.Commands.SendSwapRefused("swaphumanoff", new GamerFarm.Config.BotConfig { LegitMode = true }, ssYes)?.Contains("Let add-ons send card swaps to other people", StringComparison.Ordinal) == true));
	GamerFarm.Core.Said? ssSent = GamerFarm.Commands.HumanModeSent(true, ssYes, "human1", "76561198000000001", 3);
	Check("sendswap (2.1.3): each swap an add-on sends from a human-mode account is an INFO line - the add-on, the account, the partner, the cards",
		ssSent is { } said && (said.ToEnglish() == "add-on Matcher sent a trade offer from human1, which is in human mode · to 76561198000000001 · 3 card(s) each way")
		&& (GamerFarm.Commands.HumanModeSent(false, ssYes, "robot1", "1", 3) == null) && (GamerFarm.Commands.HumanModeSent(true, null, "human1", "1", 3) == null)
		&& ssSource.Contains("if (HumanModeSent(bot.Cfg.LegitMode, trust, bot.Name, to, giving.Count) is { } humanSent) {\n\t\t\tLog.Info(humanSent, bot.Name);", StringComparison.Ordinal),
		ssSent?.ToEnglish() ?? "null");
	Check("sendswap (2.1.3): an add-on's command line carries its name to sendswap, and only an add-on's",
		SsSrc("Plugins/Host.cs").Contains("RunLoggedAsync(mgr, line, \"plugin\", _owner)", StringComparison.Ordinal)
		&& ssSource.Contains("Plugins.PluginHost.Trust? trust = addon == null ? null : Plugins.PluginHost.TrustOf(addon);", StringComparison.Ordinal)
		&& (GamerFarm.Plugins.PluginHost.TrustOf("no-such-addon") is { CanTrade: true, Confirmed: false }));
	Check("add-ons (2.1.3): one that can trade loads without the yes but is said in the log, and switching one on asks first (Plugins page, not farm.gamer.mom)",
		SsSrc("Plugins/PluginHost.cs").Contains("if (canTrade && !TradeScan.Confirmed(hash)) {\n\t\t\t\tGamerFarm.Log.Attention(", StringComparison.Ordinal)
		&& SsSrc("Web/WebHost.cs").Contains("if (body.Enabled && (Plugins.PluginHost.TradeQuestion(body.Name, body.Confirm) is { } question)) {", StringComparison.Ordinal)
		&& SsSrc("Web/FarmWeb.cs").Contains("[\"POST /api/plugins/confirm\"] = Access.Refused", StringComparison.Ordinal)
		&& SsSrc("wwwroot/app.js").Contains("tradeAddonAsk(name, () => togglePlugin(name, true, true));", StringComparison.Ordinal)
		&& SsSrc("wwwroot/app.js").Contains("tradeAddonAsk(x ? x.Name : id, () => installAddon(id, true));", StringComparison.Ordinal)
		&& SsSrc("wwwroot/app.js").Contains("(state.TradeAddonsWaiting || []).forEach", StringComparison.Ordinal));

	// ── rule 4: only spare copies go - 'sell''s keep rule, never the last copy, never one a badge still needs ──
	static GamerFarm.Core.CardExchange.OwnCard SsOwn(ulong asset, uint game, ulong cls, string name) =>
		new(asset, cls, game, $"{game}-{name}", name, true, 1);
	List<GamerFarm.Core.CardExchange.OwnCard> ssOwnCards = [
		SsOwn(1, 100, 11, "Alpha"),                                                     // one copy only
		SsOwn(2, 100, 12, "Beta"), SsOwn(3, 100, 12, "Beta"),                             // two copies
		SsOwn(4, 200, 21, "Gamma"), SsOwn(5, 200, 21, "Gamma"),                           // two copies, a maxed badge
		SsOwn(6, 300, 31, "Delta"), SsOwn(7, 300, 31, "Delta"), SsOwn(8, 300, 31, "Delta")  // three copies
	];
	GamerFarm.Core.CardExchange.Rules ssNoKeep = new(1, [], []);
	Dictionary<uint, int> ssLv = new() { [100] = 0, [200] = 5, [300] = 0 };
	HashSet<ulong> ssNone = [];
	List<string> SsNotSpare(IReadOnlyCollection<ulong> give, Func<uint, bool?> whole, bool buying = false, IReadOnlySet<ulong>? leaving = null,
		GamerFarm.Core.CardExchange.Rules? rules = null) =>
		GamerFarm.Commands.NotSpare(ssOwnCards, give, leaving ?? ssNone, ssLv, whole, buying, rules ?? ssNoKeep);
	Check("sendswap rule 4: a card held only once never goes, and is named", SsNotSpare([1], static _ => false) is ["Alpha"]);
	Check("sendswap rule 4: a partial set keeps one of each - the second copy is spare", SsNotSpare([2], static _ => false).Count == 0);
	Check("sendswap rule 4: a whole set keeps a copy for every level still to craft - two of five aren't spare", SsNotSpare([2], static _ => true) is ["Beta"]);
	Check("sendswap rule 4: not knowing whether the set is whole keeps as a whole one does", SsNotSpare([2], static _ => null) is ["Beta"]);
	Check("sendswap rule 4: buying cards on keeps a partial set's copies for its levels too", SsNotSpare([2], static _ => false, buying: true) is ["Beta"]);
	Check("sendswap rule 4: a finished badge needs nothing more, but the last copy still stays",
		(SsNotSpare([4], static _ => true).Count == 0) && (SsNotSpare([4, 5], static _ => true) is ["Gamma"]));
	Check("sendswap rule 4: two copies asked of three in a partial set go; all three never do",
		(SsNotSpare([6, 7], static _ => false).Count == 0) && (SsNotSpare([6, 7, 8], static _ => false) is ["Delta"]));
	Check("sendswap rule 4: a copy already on another offer doesn't count as held", SsNotSpare([2], static _ => false, leaving: new HashSet<ulong> { 3 }) is ["Beta"]);
	Check("sendswap rule 4: the never-touch lists and 'Keep this ssMany' win",
		(SsNotSpare([6], static _ => false, rules: new GamerFarm.Core.CardExchange.Rules(1, [300], [])) is ["Delta"])
		&& (SsNotSpare([6], static _ => false, rules: new GamerFarm.Core.CardExchange.Rules(1, [], ["Delta"])) is ["Delta"])
		&& (SsNotSpare([6], static _ => false, rules: new GamerFarm.Core.CardExchange.Rules(3, [], [])) is ["Delta"]));
	Check("sendswap rule 4: every card that isn't spare is named, once", SsNotSpare([1, 2, 4, 5, 6], static _ => true).Order().SequenceEqual(["Alpha", "Beta", "Delta", "Gamma"]), string.Join(", ", SsNotSpare([1, 2, 4, 5, 6], static _ => true)));
	Check("sendswap rule 4: the command refuses the whole request when any card isn't spare, before anything is sent",
		ssSource.IndexOf("if (notSpare.Count > 0)", StringComparison.Ordinal) is int ssRefuseAt and > 0
		&& (ssSource.IndexOf("Looting.SendCardSwapAsync(", StringComparison.Ordinal) > ssRefuseAt));

	// ── rule 3: confirmed by itself only when Steam's offer is a fair swap within each game ──
	static GamerFarm.Core.TradeOffers.Item SsCard(ulong asset, uint game, ulong cls, string type = "Game Trading Card", bool described = true) =>
		new(753, "6", asset, cls, 0, 1, type, $"card {cls}", game, described, "", $"{game}-card {cls}");
	static GamerFarm.Core.TradeOffers.Offer SsMade(List<GamerFarm.Core.TradeOffers.Item> giving, List<GamerFarm.Core.TradeOffers.Item> receiving) =>
		new(9001, 76561198000000001UL, GamerFarm.Core.TradeOffers.NeedsConfirmation, true, null, giving, receiving);
	Dictionary<GamerFarm.Core.SwapRules.Card, int> ssHeld = new() {
		[new(100, 12)] = 3, [new(100, 13)] = 1,   // game 100: three of card 12, one of card 13, ssNone of card 14
		[new(200, 21)] = 2
	};
	(bool Fair, GamerFarm.Core.Said Why) SsFair(GamerFarm.Core.TradeOffers.Offer o, ulong[] gave, ulong[] wanted) => GamerFarm.Commands.SwapFairToConfirm(o, gave, wanted, ssHeld);
	Check("sendswap rule 3: a spare copy for a missing card of the same game is confirmed",
		SsFair(SsMade([SsCard(1, 100, 12)], [SsCard(50, 100, 14)]), [1], [50]).Fair);
	Check("sendswap rule 3: a card from another game coming in is not confirmed",
		SsFair(SsMade([SsCard(1, 100, 12)], [SsCard(50, 300, 31)]), [1], [50]) is (false, var ssOtherGame) && ssOtherGame.ToString().Contains("one for one", StringComparison.Ordinal));
	Check("sendswap rule 3: a foil or anything else coming in is not confirmed",
		!SsFair(SsMade([SsCard(1, 100, 12)], [SsCard(50, 100, 14, "Game Foil Trading Card")]), [1], [50]).Fair
		&& !SsFair(SsMade([SsCard(1, 100, 12)], [SsCard(50, 100, 14, "Game Profile Background")]), [1], [50]).Fair);
	Check("sendswap rule 3: an item Steam didn't describe is not confirmed - it waits for the owner",
		!SsFair(SsMade([SsCard(1, 100, 12)], [SsCard(50, 100, 14, described: false)]), [1], [50]).Fair);
	Check("sendswap rule 3: an offer that isn't the one asked for is not confirmed",
		!SsFair(SsMade([SsCard(1, 100, 12)], [SsCard(51, 100, 14)]), [1], [50]).Fair
		&& !SsFair(SsMade([SsCard(1, 100, 12), SsCard(2, 100, 12)], [SsCard(50, 100, 14)]), [1], [50]).Fair);
	Check("sendswap rule 3: one that sets a set back is not confirmed",
		!SsFair(SsMade([SsCard(3, 100, 13)], [SsCard(50, 100, 12)]), [3], [50]).Fair);
	Check("sendswap rule 3: the authenticator is only used after the offer Steam made passed the check",
		ssSource.Split("ConfirmMobileAsync(").Length == 2
		&& ssSource.IndexOf("if (fair) {", StringComparison.Ordinal) is int ssFairAt and > 0
		&& ssSource.IndexOf("ConfirmMobileAsync(", StringComparison.Ordinal) > ssFairAt
		&& ssSource.IndexOf("TradeOffers.OneAsync(", StringComparison.Ordinal) is int ssReadAt and > 0 && (ssReadAt < ssFairAt)
		&& !ssSource.Contains("SendOfferAsync", StringComparison.Ordinal));
}

Checks.Block009();

Checks.Block010();

Checks.Block011();

Checks.Block012();

await Checks.Block013Async();

Checks.Block014();

Checks.Block015();

Checks.Block016();

Checks.Block017();

Checks.Block018();

Checks.Block019();

Checks.Block020();

Checks.Block021();

Checks.Block022();

Checks.Block023();

Checks.Block024();

Checks.Block025();

Checks.Block026();

Checks.Block027();

Checks.Block028();

Checks.Block029();

Checks.Block030();

Checks.Block031();

await Checks.Block032Async();

await Checks.Block033Async();

await Checks.Block034Async();

await Checks.Block035Async();

Checks.Block036();

Checks.Block037();

Checks.Block038();

Checks.Block039();

Checks.Block040();

Checks.Block041();

Checks.Block042();

Checks.Block043();

Checks.Block044();

Checks.Block045();

Checks.Block046();

await Checks.Block047Async();

await Checks.Block048Async();

await Checks.Block049Async();

await Checks.Block050Async();

await Checks.Block051Async();

await Checks.Block052Async();

Checks.Block053();

Checks.Block054();

await Checks.Block055Async();

await Checks.Block056Async();

await Checks.Block057Async();

await Checks.Block058Async();

await Checks.Block059Async();

Checks.Block060();

Checks.Block061();

Checks.Block062();

await Checks.Block063Async();

Checks.Block064();

await Checks.Block065Async();

await Checks.Block066Async();

await Checks.Block067Async();

await Checks.Block068Async();

Checks.Block069();

Checks.Block070();

await Checks.Block071Async();

await Checks.Block072Async();

await Checks.Block073Async();

await Checks.Block074Async();

Checks.Block075();

await Checks.Block076Async();

await Checks.Block077Async();

Checks.Block078();

Checks.Block079();

Checks.Block080();

Checks.Block081();

Checks.Block082();

Checks.Block083();

Checks.Block084();

Checks.Block085();

Checks.Block086();

Checks.Block087();

await Checks.Block088Async();

Checks.Block089();

Checks.Block090();

Checks.Block091();

Checks.Block092();

Checks.Block093();

await Checks.Block094Async();

await Checks.Block095Async();

Checks.Block096();

await Checks.Block097Async();

await Checks.Block098Async();

await Checks.Block099Async();

await Checks.Block100Async();

Checks.Block101();

await Checks.Block102Async();

await Checks.Block103Async();

await Checks.Block104Async();

await Checks.Block105Async();

Checks.Block106();

await Checks.Block107Async();

Checks.Block108();

await Checks.Block109Async();

await Checks.Block110Async();

Checks.Block111();

await Checks.Block112Async();

Checks.Block113();

Checks.Block114();

await Checks.Block115Async();

Checks.Block116();

Checks.Block117();

await Checks.Block118Async();

Checks.Block119();

await Checks.Block120Async();

await Checks.Block121Async();

Checks.Block122();

Checks.Block123();

Checks.Block124();

Checks.Block125();

Checks.Block126();

Checks.Block127();

Checks.Block128();

Checks.Block129();

await Checks.Block130Async();

await Checks.Block131Async();

await Checks.Block132Async();

Checks.Block133();

Checks.Block134();

await Checks.Block135Async();

Checks.Block136();

Checks.Block137();

await Checks.Block138Async();

await Checks.Block139Async();

Checks.Block140();

await Checks.Block141Async();

await Checks.Block142Async();

Checks.Block143();

Checks.Block144();

Checks.Block145();

await Checks.Block146Async();

await Checks.Block147Async();

await Checks.Block148Async();

Checks.Block149();

Checks.Block150();

Checks.Block151();

Checks.Block152();

await Checks.Block153Async();

await Checks.Block154Async();

Checks.Block155();

await Checks.Block156Async();

await Checks.Block157Async();

await Checks.Block158Async();

await Checks.Block159Async();

await Checks.Block160Async();

Checks.Block161();

await Checks.Block162Async();

await Checks.Block163Async();

await Checks.Block164Async();

await Checks.Block165Async();

Checks.Block166();

await Checks.Block167Async();

Checks.Block168();

await Checks.Block169Async();

await Checks.Block170Async();

await Checks.Block171Async();

Checks.Block172();

await Checks.Block173Async();

await Checks.Block174Async();

await Checks.Block175Async();

Checks.Block176();

await Checks.Block177Async();

await Checks.Block178Async();

await Checks.Block179Async();

await Checks.Block180Async();

Checks.Block181();

Checks.Block182();

Checks.Block183();

await Checks.Block184Async();

Checks.Block185();

await Checks.Block186Async();

Checks.Block187();

await Checks.Block188Async();

await Checks.Block189Async();

Checks.Block190();

Checks.Block191();

Checks.Block192();

Checks.Block193();

Checks.Block194();

await Checks.Block195Async();

Checks.Block196();

Checks.Block197();

Checks.Block198();

await Checks.Block199Async();

await Checks.Block200Async();

await Checks.Block201Async();

await Checks.Block202Async();

Checks.Block203();

await Checks.Block204Async();

await Checks.Block205Async();

await Checks.Block206Async();

await Checks.Block207Async();

await Checks.Block208Async();

await Checks.Block209Async();

Checks.Block210();

Checks.Block211();

await Checks.Block212Async();

// ── 'update file': the path as typed - two spaces in a row, a tab, quotes, and 'force' ──────────────────────────
if (GamerFarm.Core.SelfUpdate.Supported) {
	string tmpRoot = Path.Combine(Path.GetTempPath(), "nf-update-file-path-" + Guid.NewGuid().ToString("N"));
	string folder = Path.Combine(tmpRoot, "two  spaces");
	Directory.CreateDirectory(folder);
	string notZip = Path.Combine(folder, "nocat  farm.zip");
	File.WriteAllText(notZip, "not a zip");
	var mgr = new GamerFarm.Core.BotManager(new GamerFarm.Config.GlobalConfig { WebEnabled = false });
	MethodInfo? pathOf = typeof(Commands).GetMethod("FileAndForce", BindingFlags.NonPublic | BindingFlags.Static);
	(string Path, bool Force)? Split(string rest) => ((string, bool)?) pathOf?.Invoke(null, [rest]);

	try {
		List<string> lost = [];
		foreach (string line in new[] { $"update file {notZip}", $"update file \"{notZip}\"", $"update file {notZip} force", $"update file \"{notZip}\" FORCE", $"update file '{notZip}'\tforce" }) {
			string said = await Commands.RunAtThisPcAsync(mgr, line);
			// Found: it's read, and isn't a gamer.farm zip - not "there's no file at" a path with one space where two were.
			if (!said.Contains("nocat  farm.zip as a zip", StringComparison.Ordinal) || said.Contains("there's no file at", StringComparison.Ordinal)) {
				lost.Add($"{line} -> {said}");
			}
		}
		Check("update file: a path with two spaces in a row is found, quoted or not, with 'force' or without", lost.Count == 0, string.Join(" | ", lost));
		// A path as this kind of computer writes one: C:\ and backslashes on Windows, /tmp/ and slashes elsewhere - where a
		// backslash is a Mac Terminal's escape and comes out of a path that isn't there.
		string root = OperatingSystem.IsWindows() ? "C:\\" : "/tmp/";
		char sep = Path.DirectorySeparatorChar;
		string tabbed = $"{root}a\tb{sep}x  y.zip", noForce = $"{root}nocatforce", xZip = $"{root}x.zip";
		Check("update file: a tab inside a quoted path stays in it, and 'force' after a tab is still 'force'",
			(Split($"\"{tabbed}\"\tforce") == (tabbed, true)) && (Split("/tmp/a\tb.zip") == ("/tmp/a\tb.zip", false)),
			$"{Split($"\"{tabbed}\"\tforce")} {Split("/tmp/a\tb.zip")}");
		Check("update file: 'force' is only ever a whole word at the end",
			(Split(noForce) == (noForce, false)) && (Split("force") == ("", true)) && (Split($"{xZip}  force ") == (xZip, true))
			&& (Split("") == ("", false)), $"{Split(noForce)} {Split("force")} {Split($"{xZip}  force ")}");

		// A file dragged into a Mac's Terminal is pasted with a backslash before every space and bracket - and "there's no file
		// at" a path with the backslashes in. Off Windows, a path that isn't there is tried again without them.
		string dragged = Path.Combine(folder, "gamer.farm-v1.7.4_osx-arm64 (1).zip").Replace('\\', '/');
		File.WriteAllText(dragged, "not a zip");
		string escaped = dragged.Replace(" ", "\\ ", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
		MethodInfo? draggedP = typeof(Commands).GetMethod("DraggedPath", BindingFlags.NonPublic | BindingFlags.Static);
		string? Dragged(string typed, bool windows) => (string?) draggedP?.Invoke(null, [typed, windows]);
		Check("update file off Windows: a file dragged into the Terminal, a backslash before each space and bracket, is found",
			(Dragged(escaped, false) == dragged) && (Dragged(dragged, false) == dragged) && (Dragged("~/Downloads/a\\ b.zip", false) == "~/Downloads/a b.zip")
			&& (OperatingSystem.IsWindows() || (Split(escaped + " force") == (dragged, true))),
			$"{Dragged(escaped, false)} | {Dragged("~/Downloads/a\\ b.zip", false)}");
		Check("update file on Windows: a backslash is a folder, never taken out", Dragged(escaped, true) == escaped, Dragged(escaped, true) ?? "null");
	} finally {
		TestTemp.Gone(tmpRoot);   // tried again while a late write lets go (slow Macs)
	}
}

await Checks.Block213Async();

await Checks.Block214Async();

Checks.Block215();

await Checks.Block216Async();

Checks.Block217();

await Checks.Block218Async();

Checks.Block219();

await Checks.Block220Async();

await Checks.Block221Async();

await Checks.Block222Async();

await Checks.Block223Async();

await Checks.Block224Async();

await Checks.Block225Async();

await Checks.Block226Async();

await Checks.Block227Async();

Checks.Block228();

await Checks.Block229Async();

await Checks.Block230Async();

await Checks.Block231Async();

await Checks.Block232Async();

await Checks.Block233Async();

await Checks.Block234Async();

await Checks.Block235Async();

await Checks.Block236Async();

await Checks.Block237Async();

Checks.Block238();

await Checks.Block239Async();

await Checks.Block240Async();

Checks.Block241();

await Checks.Block242Async();

await Checks.Block243Async();

await Checks.Block244Async();

await Checks.Block245Async();

// ── 1.8.1: every command ──
// Every command in the list, every way it's typed: from the PC and from Steam chat, with no account, a wrong one, 'all' and
// its own sub-commands. Two accounts that are set up but never signed in, so nothing reaches Steam.
await CommandSweep.RunAsync(Check);
Checks.Block246();

Checks.Block247();

await Checks.Block248Async();

await Checks.Block249Async();

await Checks.Block250Async();

Checks.Block251();

Checks.Block252();

Checks.Block253();

Checks.Block254();

Checks.Block255();

Checks.Block256();

await Checks.Block257Async();

Checks.Block258();

await Checks.Block259Async();

Checks.Block260();

Checks.Block261();

Checks.Block262();

await Checks.Block263Async();

await Checks.Block264Async();

await Checks.Block265Async();

await Checks.Block266Async();

Checks.Block267();
// ── 1.8.2: card swaps with other gamer.farm users - the rules, the list, the checks on both sides, the sync; fakes only ──
await CardSwapChecks.RunAsync(Check);

// ── 1.8.2: the five switches, and card swaps beside buying cards and spare items ──
await SwitchesTogetherChecks.RunAsync(Check);

// ── 1.8.2: buying is safe when Steam is unclear - the whole purchase against a pretend Steam ──
await BuySafetyChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: card swaps can't be cheated - each attack played against the real checks; fakes only ──
await CardSwapCheatChecks.RunAsync(Check);

await Checks.Block268Async();

await Checks.Block269Async();

Checks.Block270();

await Checks.Block271Async();

// ── 1.8.2: the window's account list reaches the bottom and scrolls ──
if (OperatingSystem.IsWindows()) {
	// The owner's window (580x320, a 34px title bar): the panel runs from just under the title bar to 40px above the
	// bottom - the same as its side margins - and its rows keep their height, starting at the top.
	(int alTop, int alH, int alShown, bool alScrolls) = GamerFarm.Windows.MainWindow.SheetLayout(320, 34, 3);
	Check("window accounts: the list reaches down to the same margin at the bottom as at the sides, three accounts all shown",
		(alTop == 46) && (alTop + alH == 320 - 40) && (alShown == 3) && !alScrolls, $"{alTop} {alH} {alShown} {alScrolls}");
	(_, int alH8, int alShown8, bool alScrolls8) = GamerFarm.Windows.MainWindow.SheetLayout(320, 34, 8);
	Check("window accounts: more accounts than fit scroll inside the same panel", (alH8 == alH) && (alShown8 == 3) && alScrolls8, $"{alH8} {alShown8} {alScrolls8}");
	(int alTopBig, int alHBig, int alShownBig, bool alScrollsBig) = GamerFarm.Windows.MainWindow.SheetLayout(450, 34, 3);
	Check("window accounts: a bigger window - the panel still reaches the bottom margin, the rows aren't stretched",
		(alTopBig + alHBig == 450 - 40) && (alShownBig == 3) && !alScrollsBig, $"{alTopBig} {alHBig} {alShownBig}");
	Check("window accounts: one account shows one row", GamerFarm.Windows.MainWindow.SheetLayout(320, 34, 1) is { Visible: 1, Scrolls: false });
}

await Checks.Block272Async();

Checks.Block273();

// ── 1.8.2: buying cards - billing details, the owner's phone, the cheapest level first, sets sold instead of crafted; fakes only ──
await BuySmartChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: sell-instead-of-craft really runs - the live state on the owner's account, then each unclear case; fakes only ──
await CraftSellChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: the set finder - the cheapest whole sets on the market; fakes only ──
await SetFinderChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: buying cards - status from the market page and the inventory, bought as soon as it's confirmed; gems never lose money; spare items keep to changed settings ──
await BuyFixChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: copy settings from another account - never the account's own, the switches left off, human mode, Add account and 'copy settings'; fakes only ──
await CopySettingsChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: the shared cheapest-sets list - what goes out, what's taken back, when, and the setting; a pretend gamer.mom ──
await SetShareChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: the gems maths - each way winning in turn, the margin, kept loose when unsure, never losing money; fakes only ──
await GemsChoiceChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: settings clean-up - internals hidden, ranges on one row, merged settings with their old keys, order, defaults, setup ──
await SettingsCleanupChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 sweep: a set not known for sure waits - the market stopping part way, nothing known of its worth, a card hardly selling; fakes only ──
await SweepSetChecks.RunAsync(Check);

// ── 1.8.2 sweep: what a sale's money buys is counted past the levels the wallet already pays for; fakes only ──
await SweepWalletChecks.RunAsync(Check);

// ── 1.8.2 sweep: buying cards - the fee's tax in the plan, a purchase counted from when it's known bought; fakes only ──
await SweepBuyChecks.RunAsync(Check);

// ── 1.8.2 sweep: an order that went in without Steam giving its id - found on the market's list of open buy orders and taken back; fakes only ──
await SweepOrderChecks.RunAsync(Check);

// ── 1.8.2 sweep: a game on the keep list is never sold - its set crafted, the listing path refusing it; fakes only ──
await SweepKeepChecks.RunAsync(Check);

// ── 1.8.2 sweep: a price read right before listing or turning into gems is weighed against the gems and the price limit too; fakes only ──
await SweepGemsRuleChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 sweep: what the gems were turned into, listed - a fresh sack price, one sack at a time, cards by the spare items rules ──
await SweepGemsSellChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 sweep: copying settings never starts spending, trading, sending or commands on the account copied to; the preview hides nothing ──
await SweepCopyChecks.RunAsync(Check);

// ── 1.8.2 sweep: fair card swaps keep to the keep lists like paired swaps; a paired swap's hold asked with its trade token; fakes only ──
await SweepSwapChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 sweep: listings - the price a buyer is really charged written down; an unreadable answer never 'no listings'; fakes only ──
await SweepListingChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2: cards worth more sold than the levels they'd make ("dear" games) - sold, and left alone by buying and packs; fakes only ──
await DearCardsChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
// ── 1.8.2: gems fixes - packs made to sell agree with the seller, pack prices the most promising first, gems worth what a sack pays, gem values kept, sealed packs weighed, the price limit said once a day; fakes only ──
await GemsFixChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
// ── 1.8.2 quick sets: the cheapest lists read whole and fast, the cheapest level first, looks sooner while money is left, the most to pay for a level; fakes only ──
await QuickSetsChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
// ── 1.8.2 money fixes: a steady most per level, money's worth never overstated, dear cards and sets kept to the gems and the minimum, bought cards protected, unsure purchases settled; fakes only ──
await MoneyFixChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 review fixes (safe half): the market hold, Steam's refusals, retries that back off, the market's own 429 wait and hourly cap, human mode spacing, restarts mid-send; fakes only ──
await SafeChecks182.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 "Protect refunds only for games over": what was paid, else the store's regular price; not known - protected; fakes only ──
await RefundPriceChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 "Show in the app's log": what the window and the dashboard show by kind; the file keeps everything ──
await LogShowChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 trade-locked spare items: gems now when worth more, else kept until the lock ends; locked for good - gems; keep lists and caps as any; fakes only ──
await LockedSpareChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// ── 1.8.2 live-test polish: a quick buy preview that leads with blocks, 'buy do' on a held market, a small-hours reroll, the wallet in 'levelup', swaps and trade holds, email confirmations; fakes only ──
await Polish182Checks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

await Checks.Block274Async();

Checks.Block275();

Checks.Block276();

Checks.Block277();

Checks.Block278();

Checks.Block279();

Checks.Block280();

Checks.Block281();

Checks.Block282();

Checks.Block283();

await Checks.Block284Async();

Checks.Block285();

Checks.Block286();

Checks.Block287();

await Checks.Block288Async();

Checks.Block289();

await Checks.Block290Async();

await Checks.Block291Async();

await Checks.Block292Async();

await Checks.Block293Async();

// ── 1.9.0 stress: hostile plugins (throwing, blocking, never finishing, flooding), files with nulls and times that are none, rep4rep answering garbage ──
await StressChecks190.RunAsync(Check);

// Updating as a systemd service: the helper script for real, and the handshake that says the unit has it.
await ServiceUpdateChecks.RunAsync(Check);

// rep4rep's "Skip comments worth less than": run through the add-on's real loop step against a pretend rep4rep.
await Rep4RepMinimumChecks.RunAsync(Check);

// 1.9.1: add-ons answering trade offers - the app's own rules around them, with pretend add-ons and a pretend Steam.
await AddonTradeChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// 1.9.2: farm.gamer.mom - the dashboard from that website, talking to this app on 127.0.0.1: CORS for that one origin, pairing, and the gate.
await FarmWebChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

// 2.0.2: one-time sign-in links - who may ask, once and 60 seconds, the same session as the password, the lockout, and from outside.
await SignInLinkChecks.RunAsync(Check, Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

Checks.Block294();

Checks.Block295();

Checks.Block296();

Checks.Block297();

// ── safety audit (2026-12): see SafetyChecks ──────────────────────────────────────────────────────────────────────────
await SafetyChecks.RunAsync(Check);

// ── per-risk achievement opt-ins (2026-12): see CoopOptInChecks ─────────────────────────────────────────────────────
await CoopOptInChecks.RunAsync(Check);

// ── issues #15-#18 (2026-12): see IssueChecks ────────────────────────────────────────────────────────────────────────────
IssueChecks.Run(Check);

// ── 2.1.8: changing a listing's price where it stands (see PriceChangeChecks) ───────────────────────────────────────────
await PriceChangeChecks.RunAsync(Check);

// ── 2.2.2: buy orders through the rebuilt market's own actions, the old addresses behind them (see BuyActionChecks) ─────
await BuyActionChecks.RunAsync(Check);
await SaleVoteChecks.RunAsync(Check);

// ── 2.2.3: wallet codes on the store, the drop wait learned per account, "all cards done" sent once (see WalletDropsChecks) ──
await WalletDropsChecks.RunAsync(Check);

// ── 2.2.3: "Most valuable cards first", and the dashboard card list's buttons (see CardOrderChecks) ─────────────────────
await CardOrderChecks.RunAsync(Check);

// ── 2.3.1: copying a friend's achievement order and timing (see FriendOrderChecks) ────────────────────────────────────────
await FriendOrderChecks.RunAsync(Check);

// ── 2.3.0: price history and patient buy orders (see PatientBuyChecks) ─────────────────────────────────────────────────
await PatientBuyChecks.RunAsync(Check);

// ── 2.3.0: Confirm and Deny buttons in Telegram and Discord alerts (see ChatButtonChecks) ─────────────────────────────────
await ChatButtonChecks.RunAsync(Check);

// ── 2.1.8: the dashboard's Market page - listings and a price changed where it stands (see MarketPageChecks) ─────────────
await MarketPageChecks.RunAsync(Check);

// ── 2.1.0: fewer writes to disk (see DiskWriteChecks) ─────────────────────────────────────────────────────────────────
await DiskWriteChecks.RunAsync(Check);

// ── expiring seasonal cards in "cards worth more sold than kept" (see ExpiryDearChecks) ────────────────────────────────
await ExpiryDearChecks.RunAsync(Check);

// ── single foil cards from unstarted foil badges (see SingleFoilChecks) ───────────────────────────────────────────────
await SingleFoilChecks.RunAsync(Check);

List<string> leftInTemp = await TestTemp.EndAsync();
Check("temp: every check deletes the temp folders and files it made", leftInTemp.Count == 0, string.Join(", ", leftInTemp));
Console.WriteLine($"settings: {GamerFarm.Config.Settings.Global.Count} global ({GamerFarm.Config.Settings.Global.Count(d => !d.Advanced && !d.Hidden)} basic, {GamerFarm.Config.Settings.Global.Count(d => d.Hidden)} hidden), "
	+ $"{GamerFarm.Config.Settings.Bot.Count} per account ({GamerFarm.Config.Settings.Bot.Count(d => !d.Advanced && !d.Hidden)} basic, {GamerFarm.Config.Settings.Bot.Count(d => d.Hidden)} hidden); "
	+ $"a new account shows {GamerFarm.Config.Settings.BasicView(false, new GamerFarm.Config.BotConfig()).Count}, the global page {GamerFarm.Config.Settings.BasicView(true, new GamerFarm.Config.GlobalConfig()).Count}");
Console.WriteLine(Checks.Fails == 0 ? "all passed" : $"{Checks.Fails} failed");
return Checks.Fails;
