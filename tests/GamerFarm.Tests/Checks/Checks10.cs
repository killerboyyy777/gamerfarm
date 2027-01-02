using System.Collections;
using System.Reflection;
using GamerFarm;

/// <summary>Part of the checks: one method a block, so the compiler never holds them all at once. Program.cs calls them in order.</summary>
internal static partial class Checks {
// ── market prices ask as "gamer.farm/<version>": the market answers 429 to the browser string every time ─────────
internal static void Block161() {
	var market = GamerFarm.Core.Browser.Market(TimeSpan.FromSeconds(5));
	string sent = string.Join(" ", market.DefaultRequestHeaders.UserAgent.Select(static p => p.ToString()));
	Check("market: price lookups go under the app's own name, never the browser string", sent == GamerFarm.Core.Browser.MarketAgent
		&& GamerFarm.Core.Browser.MarketAgent.StartsWith("gamer.farm/", StringComparison.Ordinal) && !sent.Contains("Chrome", StringComparison.Ordinal), sent);
	string book = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", "Core", "PriceBook.cs"));
	Check("market: price lookups send an Accept header - without one the market answers 429 every time", market.DefaultRequestHeaders.Accept.Count > 0,
		string.Join(", ", market.DefaultRequestHeaders.Accept));
	Check("market: the price book's client is the market one", book.Contains("Http = Browser.Market(", StringComparison.Ordinal) && !book.Contains("Browser.Anonymous(", StringComparison.Ordinal));
}

// ── the market, asked two ways: a refusal one way turns the next request the other way; both refused is the pause ────
internal static async Task Block162Async() {
	const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
	Type pb = typeof(GamerFarm.PriceBook);
	string realRoot = GamerFarm.Config.ConfigStore.Root;
	GamerFarm.Config.GlobalConfig liveBefore = GamerFarm.Config.Live.Global;
	GamerFarm.Core.BotManager? hostBefore = GamerFarm.Core.BotManager.Instance;
	string tmpRoot = Path.Combine(Path.GetTempPath(), "nf-market-ways-" + Guid.NewGuid().ToString("N"));
	FieldInfo F(string n) => pb.GetField(n, All)!;
	T Field<T>(string n) => (T) F(n).GetValue(null)!;
	PropertyInfo gapP = pb.GetProperty("GapForTests", All)!;
	object httpBefore = F("Http").GetValue(null)!, httpBBefore = F("HttpB").GetValue(null)!;
	string host = GamerFarm.Core.WebSession.Community.Host;
	string tag = Guid.NewGuid().ToString("N")[..6];
	string Src(string rel) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", rel)).Replace("\r\n", "\n");

	void OpenHost() {
		((System.Collections.IDictionary) typeof(GamerFarm.Core.Limiters).GetField("WebBackoff", All)!.GetValue(null)!).Remove(host);
		GamerFarm.Core.Limiters.Remember(host, DateTime.MinValue, 0);
	}

	// A market that has answered before, the app's own way, nothing pausing.
	void Fresh() {
		OpenHost();
		F("_coolLoaded").SetValue(null, true);
		F("_coolUntil").SetValue(null, DateTime.MinValue);
		F("_coolSeconds").SetValue(null, 0);
		F("_saidRefused").SetValue(null, false);
		F("_way").SetValue(null, 0);
		F("_goodWay").SetValue(null, 0);
		F("_refusedInRow").SetValue(null, 0);
		F("_checkFirst").SetValue(null, false);
		F("_searchOffUntil").SetValue(null, DateTime.MinValue);
		F("_searchOffMinutes").SetValue(null, 0);
		F("_searchDoubt").SetValue(null, -1);
		Quiet();
		((System.Collections.IDictionary) F("Suspects").GetValue(null)!).Clear();
		F("_marketDown").SetValue(null, false);
		F("_lastCall").SetValue(null, DateTime.MinValue);
		GamerFarm.Core.Limiters.Remember("market", DateTime.MinValue, 0);
		GamerFarm.Core.Limiters.Remember("market-way", DateTime.UtcNow, 0);
	}

	// When each way last got an answer - none since the start, or a few minutes ago.
	DateTime[] AnsweredAt() => (DateTime[]) F("AnsweredAt").GetValue(null)!;
	void Quiet() => Array.Fill(AnsweredAt(), DateTime.MinValue);
	void AnsweredLately(int way) => AnsweredAt()[way] = DateTime.UtcNow.AddMinutes(-3);

	// The pretend market. Each way answers as `answer` says; every request sent is noted - which way, what, when, and the
	// headers it went with. Nothing reaches Steam.
	List<(char Way, string Path, string Query, DateTime At, string Accept, string Agent)> sent = [];
	List<string> stock = [];   // what a search page lists, each at 12 cents
	HttpResponseMessage Status(int code) => new((System.Net.HttpStatusCode) code);
	HttpResponseMessage Json(string json) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };
	HttpResponseMessage Price(HttpRequestMessage r) => r.RequestUri!.AbsolutePath.StartsWith("/market/priceoverview", StringComparison.Ordinal)
		? Json("""{"success":true,"lowest_price":"$1.23","median_price":"$1.20"}""")
		: Json(System.Text.Json.JsonSerializer.Serialize(new {
			success = true, start = 0, pagesize = 10, total_count = stock.Count,
			results = stock.Select(static h => new { hash_name = h, sell_listings = 5, sell_price = 12 })
		}));
	bool IsSearch(HttpRequestMessage r) => SteamSearch.IsSearch(r);
	Func<char, HttpRequestMessage, HttpResponseMessage> answer = (_, r) => Price(r);
	FakePing Way(char w) => new((request, _) => {
		lock (sent) {
			sent.Add((w, SteamSearch.Path(request), Uri.UnescapeDataString(SteamSearch.Query(request)), DateTime.UtcNow, request.Headers.Accept.ToString(), request.Headers.UserAgent.ToString()));
		}
		return Task.FromResult(answer(w, request));
	});
	// Each pretend client goes out with the real one's headers, so what is checked is what each way really sends.
	HttpClient Dressed(HttpMessageHandler handler, HttpClient real) {
		HttpClient c = new(handler);
		foreach (KeyValuePair<string, IEnumerable<string>> h in real.DefaultRequestHeaders) {
			c.DefaultRequestHeaders.TryAddWithoutValidation(h.Key, h.Value);
		}
		return c;
	}
	string Ways() {
		lock (sent) {
			return string.Concat(sent.Select(static s => s.Way));
		}
	}
	Task<bool> PriceAll(params (uint, string)[] wanted) => GamerFarm.PriceBook.PriceAsync([.. wanted], 100, CancellationToken.None);
	decimal? Known(uint app, string hash) => GamerFarm.PriceBook.Known(app, hash);

	try {
		GamerFarm.Config.ConfigStore.UseRoot(tmpRoot);
		GamerFarm.Config.Live.Global = new GamerFarm.Config.GlobalConfig { MarketGapSeconds = 8, WebRequestGapMs = 0 };
		gapP.SetValue(null, 0d);
		F("Http").SetValue(null, Dressed(Way('A'), GamerFarm.Core.Browser.Market(TimeSpan.FromSeconds(5))));
		F("HttpB").SetValue(null, Dressed(Way('B'), GamerFarm.Core.Browser.MarketAsBrowser(TimeSpan.FromSeconds(5))));

		// 1. A 429 the app's own way: the next request goes as the browser, gets its answer, and that way is kept.
		Fresh();
		answer = (w, r) => w == 'A' ? Status(429) : Price(r);
		bool one = await PriceAll((730, $"Way One {tag}"));
		Check("market ways: a 429 one way - the next request goes the other way and is answered, no pause at all",
			one && (Ways() == "AB") && (Known(730, $"Way One {tag}") == 1.23m) && (GamerFarm.PriceBook.PausedUntil == null) && (Field<int>("_coolSeconds") == 0), Ways());
		Check("market ways: the way that answered is remembered - in the state file too, like the pause",
			(Field<int>("_goodWay") == 1) && (GamerFarm.Core.Limiters.Remembered("market-way").Minutes == 1));

		lock (sent) sent.Clear();
		await PriceAll((730, $"Way Two {tag}"));
		F("_coolLoaded").SetValue(null, false);   // as after a restart
		F("_way").SetValue(null, 0);
		F("_goodWay").SetValue(null, 0);
		pb.GetMethod("LoadCool", All)!.Invoke(null, []);
		Check("market ways: the next request goes the way that last got an answer first - and still does after a restart",
			(Ways() == "B") && (Field<int>("_way") == 1) && (Field<int>("_goodWay") == 1), Ways());

		// 403, and a web page where the prices should be: refusals too - each from a way that hasn't answered lately.
		lock (sent) sent.Clear();
		Quiet();
		answer = (w, r) => w == 'B' ? Status(403) : Price(r);
		await PriceAll((730, $"Way Three {tag}"));
		string forbidden = Ways();
		lock (sent) sent.Clear();
		Quiet();
		answer = (w, r) => w == 'A' ? Json("<!DOCTYPE html>\n<html><body>Access Denied</body></html>") : Price(r);
		await PriceAll((730, $"Way Four {tag}"));
		Check("market ways: a 403, or a block page instead of prices, from a way not answering lately turns the next request the other way - and the page is no price",
			(forbidden == "BA") && (Ways() == "AB") && (Known(730, $"Way Three {tag}") == 1.23m) && (Known(730, $"Way Four {tag}") == 1.23m) && (Field<int>("_goodWay") == 1),
			$"{forbidden} / {Ways()}");

		// 2. Both refused in a row - neither had answered lately: the market refusing, 90 seconds and a little, nothing asked meanwhile.
		Fresh();
		lock (sent) sent.Clear();
		answer = (_, _) => Status(429);
		bool went = await PriceAll((730, $"Ladder {tag}"));
		DateTime? firstPause = GamerFarm.PriceBook.PausedUntil;
		bool held = !await PriceAll((730, $"Ladder {tag}"));
		Check("market ways: refused both ways in a row - a 90-second pause (a little more at random, never less), nothing asked meanwhile",
			!went && held && (Ways() == "AB") && (Field<int>("_coolSeconds") == 90) && (firstPause is { } fp) && (fp >= DateTime.UtcNow.AddSeconds(88)) && (fp <= DateTime.UtcNow.AddSeconds(113)),
			$"{Ways()} / {firstPause:HH:mm:ss}");
		Check("market ways: after both were refused, the request at the pause's end goes the other way from the last refused", (Field<int>("_way") == 0) && (Field<int>("_refusedInRow") == 0));

		List<int> steps = [];
		lock (sent) sent.Clear();
		for (int i = 0; i < 8; i++) {
			F("_coolUntil").SetValue(null, DateTime.MinValue);   // the pause is over - and the market still refuses
			await PriceAll((730, $"Ladder {tag}"));
			steps.Add(Field<int>("_coolSeconds"));
		}
		Check("market ways: still refused - 5, 15, 30, 60, 120, 240 minutes, then twice a day, said once",
			steps.SequenceEqual([300, 900, 1800, 3600, 7200, 14400, 43200, 43200]) && Field<bool>("_saidRefused"), string.Join(",", steps));
		Check("market ways: one request at the end of each pause, the ways taking turns", Ways() == "ABABABAB", Ways());

		F("_coolUntil").SetValue(null, DateTime.MinValue);
		answer = (_, r) => Price(r);
		bool back = await PriceAll((730, $"Ladder {tag}"));
		Check("market ways: an answer either way starts the ladder again from 90 seconds",
			back && (Field<int>("_coolSeconds") == 0) && !Field<bool>("_saidRefused"));

		// 3. The first request after a pause - or at the start - is one real wanted item on its own; then searches again.
		Fresh();
		F("_checkFirst").SetValue(null, true);
		stock.Clear();
		stock.AddRange([$"7700-First{tag} (Trading Card)", $"7700-Second{tag} (Trading Card)", $"7700-Third{tag} (Trading Card)"]);
		lock (sent) sent.Clear();
		bool firstDone = await PriceAll([.. stock.Select(static h => ((uint) 753, h))]);
		Check("market ways: the first request after a pause is the first wanted item alone (priceoverview) - a real price, never a probe; then a search page",
			firstDone && (sent.Count == 2) && (sent[0].Path == "/market/priceoverview/") && sent[0].Query.Contains($"7700-First{tag}", StringComparison.Ordinal)
			&& sent[1].Path.StartsWith("/market/search", StringComparison.Ordinal) && stock.All(h => Known(753, h) is not null),
			string.Join(" ", sent.Select(static s => s.Path)));

		// 4. A search refused, then the single lookup after it answered the same way: it's the searches - priced one at a
		// time, no pause; searches later.
		Fresh();
		AnsweredLately(0);
		answer = (_, r) => IsSearch(r) ? Status(429) : Price(r);
		List<(uint, string)> cards = [.. Enumerable.Range(0, 4).Select(i => ((uint) 753, $"7800-Card{i}{tag} (Trading Card)"))];
		lock (sent) sent.Clear();
		bool fellBack = await PriceAll([.. cards]);
		int searches = sent.Count(static s => s.Path.StartsWith("/market/search", StringComparison.Ordinal)), singles = sent.Count(static s => s.Path == "/market/priceoverview/");
		Check("market ways: a search 429 followed by an answered single lookup - searches off, no pause; every item priced by itself",
			fellBack && (searches == 1) && (singles == 4) && (sent[1].Path == "/market/priceoverview/") && (sent[1].Way == sent[0].Way) && GamerFarm.PriceBook.SearchOff
			&& (GamerFarm.PriceBook.PausedUntil == null) && cards.All(c => Known(c.Item1, c.Item2) == 1.23m) && (Field<int>("_searchOffMinutes") == 30),
			$"{searches} searches, {singles} single, {Ways()}");
		List<(uint App, string Hash)> nineCards = [.. Enumerable.Range(0, 9).Select(i => ((uint) 753, $"7810-Est{i}{tag} (Trading Card)"))];
		int sentBefore = sent.Count;
		(string? plannerSearch, bool plannerSent) = await GamerFarm.PriceBook.MarketGetAsync("/market/search/render/?norender=1&appid=753&start=0&count=100&currency=1", CancellationToken.None);
		Check("market ways: meanwhile a request is one item, the estimate counts one each, and the planner's searches aren't sent",
			(GamerFarm.PriceBook.NextAsk(nineCards).Search == null) && (GamerFarm.PriceBook.RequestsFor(nineCards) == 9) && (plannerSearch == null) && !plannerSent && (sent.Count == sentBefore));

		F("_searchOffUntil").SetValue(null, DateTime.UtcNow.AddSeconds(-1));   // the time is up
		answer = (_, r) => Price(r);
		stock.Clear();
		stock.AddRange([$"7900-A{tag} (Trading Card)", $"7900-B{tag} (Trading Card)", $"7900-C{tag} (Trading Card)"]);
		lock (sent) sent.Clear();
		await PriceAll([.. stock.Select(static h => ((uint) 753, h))]);
		Check("market ways: searches are tried again once the time is up - answered, they're back in use",
			(sent.Count == 1) && sent[0].Path.StartsWith("/market/search", StringComparison.Ordinal) && !GamerFarm.PriceBook.SearchOff && (Field<int>("_searchOffMinutes") == 0),
			string.Join(" ", sent.Select(static s => s.Path)));

		// Refused again and again: left alone longer each time.
		answer = (_, r) => IsSearch(r) ? Status(429) : Price(r);
		List<int> offFor = [];
		for (int i = 0; i < 2; i++) {
			F("_searchOffUntil").SetValue(null, DateTime.MinValue);
			await PriceAll([.. Enumerable.Range(0, 3).Select(k => ((uint) 753, $"80{i}0-Again{k}{tag} (Trading Card)"))]);
			offFor.Add(Field<int>("_searchOffMinutes"));
		}
		Check("market ways: searches still refused when tried again - left alone 30 minutes, then 60", offFor.SequenceEqual([30, 60]) && (GamerFarm.PriceBook.PausedUntil == null), string.Join(",", offFor));

		// A search refused and the single lookup after it refused too: the market's limit on the connection, not searches -
		// a pause after those two, and searches stay on. Its end asks one item, the other way.
		Fresh();
		AnsweredLately(0);
		answer = (_, _) => Status(429);
		List<(uint, string)> late = [.. Enumerable.Range(0, 3).Select(i => ((uint) 753, $"8100-Late{i}{tag} (Trading Card)"))];
		lock (sent) sent.Clear();
		bool paused = !await PriceAll([.. late]);
		string limitRun = string.Join(" ", sent.Select(static s => $"{s.Way}{s.Path}"));
		bool limitTold = paused && (sent.Count == 2) && sent[0].Path.StartsWith("/market/search", StringComparison.Ordinal) && (sent[1].Path == "/market/priceoverview/")
			&& (sent[0].Way == 'A') && (sent[1].Way == 'A') && (Field<int>("_coolSeconds") == 90) && !GamerFarm.PriceBook.SearchOff && (Field<int>("_searchOffMinutes") == 0);
		F("_coolUntil").SetValue(null, DateTime.MinValue);
		answer = (_, r) => Price(r);
		stock.Clear();
		stock.AddRange(late.Select(static l => l.Item2));
		lock (sent) sent.Clear();
		bool resumed = await PriceAll([.. late]);
		Check("market ways: a search 429 followed by a refused single lookup - a pause after two requests, searches kept on",
			limitTold, limitRun);
		Check("market ways: ...and the pause's end asks one item the other way, then searches again",
			resumed && (sent.Count == 2) && (sent[0].Path == "/market/priceoverview/") && (sent[0].Way == 'B') && sent[1].Path.StartsWith("/market/search", StringComparison.Ordinal)
			&& !GamerFarm.PriceBook.SearchOff && (GamerFarm.PriceBook.PausedUntil == null) && late.All(c => Known(c.Item1, c.Item2) is not null),
			string.Join(" ", sent.Select(static s => $"{s.Way}{s.Path}")));

		// The market's limit on the connection: way A was answering until a moment ago (and B a little before), and is
		// refused - the same whichever way is asked, so it pauses at once on ONE request, not two.
		Fresh();
		AnsweredLately(0);
		AnsweredLately(1);
		answer = (_, _) => Status(429);
		lock (sent) sent.Clear();
		bool limited = !await PriceAll((730, $"Limit One {tag}"), (730, $"Limit Two {tag}"));
		string limitedWays = Ways();
		int limitPause = Field<int>("_coolSeconds");
		F("_coolUntil").SetValue(null, DateTime.MinValue);   // the pause is over
		lock (sent) sent.Clear();
		bool stillLimited = !await PriceAll((730, $"Limit One {tag}"), (730, $"Limit Two {tag}"));
		Check("market ways: a 429 from a way that was answering - the IP limit: ONE request, then the pause",
			limited && (limitedWays == "A") && (limitPause == 90) && stillLimited, $"{limitedWays} / {limitPause}");
		Check("market ways: ...and the end of the pause sends ONE request, the other way", (Ways() == "B") && (GamerFarm.PriceBook.PausedUntil != null) && (Field<int>("_coolSeconds") == 300), Ways());
		answer = (_, r) => Price(r);
		F("_coolUntil").SetValue(null, DateTime.MinValue);
		lock (sent) sent.Clear();
		bool limitOver = await PriceAll((730, $"Limit One {tag}"), (730, $"Limit Two {tag}"));
		Check("market ways: once the limit is over, the request at the pause's end is answered and that way is kept",
			limitOver && (Ways() == "AA") && (Field<int>("_goodWay") == 0) && (Field<int>("_coolSeconds") == 0), Ways());

		// No answer from either way lately (or ever, this run): a refusal may be how the request is written - the next
		// request goes the other way at once.
		Fresh();
		answer = (w, r) => w == 'A' ? Status(429) : Price(r);
		lock (sent) sent.Clear();
		bool switched = await PriceAll((730, $"Switch Now {tag}"));
		Check("market ways: a 429 with no recent answer from either way - the other way asked at once, no pause",
			switched && (Ways() == "AB") && (GamerFarm.PriceBook.PausedUntil == null) && (Field<int>("_goodWay") == 1), Ways());

		// 5. The gap wanders: 10 seconds give or take a quarter, and every four add up to exactly forty.
		gapP.SetValue(null, 10d);
		Field<Queue<double>>("Wobble").Clear();
		MethodInfo nextGap = pb.GetMethod("NextGap", All)!;
		List<double> wobbleGaps = [.. Enumerable.Range(0, 4000).Select(_ => ((TimeSpan) nextGap.Invoke(null, [])!).TotalSeconds)];
		Check("market jitter: the gap is 10s give or take a quarter - never under 7.5s, never over 12.5s, never the same rhythm",
			wobbleGaps.All(static g => (g >= 7.5 - 1e-9) && (g <= 12.5 + 1e-9)) && (wobbleGaps.Distinct().Count() > 100) && (wobbleGaps.Min() < 8) && (wobbleGaps.Max() > 12),
			$"{wobbleGaps.Min():0.000}-{wobbleGaps.Max():0.000}s, {wobbleGaps.Distinct().Count()} different");
		Check("market jitter: every four gaps add up to exactly four - on average never faster than one request per gap",
			wobbleGaps.Chunk(4).All(static c => Math.Abs(c.Sum() - 40) < 1e-6) && (Math.Abs(wobbleGaps.Average() - 10) < 1e-6), $"average {wobbleGaps.Average():0.000000}s");

		// 6. The rate, with both ways and a retry for every item: never over one request per gap.
		Fresh();
		const double Gap = 0.1;
		gapP.SetValue(null, Gap);
		Field<Queue<double>>("Wobble").Clear();
		int aCalls = 0, bCalls = 0;
		// Each way refuses every other request it gets - never both in a row - so every item takes a refusal and a retry:
		// neither is ever counted as answering lately, so each refusal turns the next request the other way.
		answer = (w, r) => {
			bool no = w == 'A' ? (++aCalls % 2 == 1) : (++bCalls % 2 == 0);
			Quiet();
			return no ? Status(429) : Price(r);
		};
		lock (sent) sent.Clear();
		bool paced = await PriceAll([.. Enumerable.Range(0, 10).Select(i => ((uint) 730, $"Pace {i} {tag}"))]);
		List<DateTime> at;
		lock (sent) at = [.. sent.Select(static s => s.At)];
		List<double> intervals = [.. at.Zip(at.Skip(1)).Select(static p => (p.Second - p.First).TotalSeconds)];
		// Timers on a busy Windows box can wake a few milliseconds early (73ms seen against a 75ms floor for a 100ms gap).
		Check("market rate: 10 items, each refused one way and answered the other - 20 requests, each one at least three quarters of a gap after the last",
			paced && (at.Count == 20) && intervals.All(static i => i >= (Gap * 0.75) - 0.01) && (GamerFarm.PriceBook.PausedUntil == null),
			$"{at.Count} requests, {Ways()}, shortest {intervals.DefaultIfEmpty().Min() * 1000:0}ms");
		Check("market rate: the 19 gaps between them took at least 18.75 gaps' time - on average never more than one request per gap",
			intervals.Sum() >= (Gap * 18.75) - 0.05, $"{intervals.Sum():0.000}s");

		// 7. Both ways ask with an Accept header - and say different things.
		var mA = GamerFarm.Core.Browser.Market(TimeSpan.FromSeconds(5));
		var mB = GamerFarm.Core.Browser.MarketAsBrowser(TimeSpan.FromSeconds(5));
		string agentB = mB.DefaultRequestHeaders.UserAgent.ToString();
		Check("market ways: both send Accept (none at all was answered 429 every time), the browser way with Accept-Language too",
			(mA.DefaultRequestHeaders.Accept.Count > 0) && (mB.DefaultRequestHeaders.Accept.Count > 0)
			&& mB.DefaultRequestHeaders.AcceptLanguage.Count > 0
			&& (agentB == GamerFarm.Core.Browser.MarketBrowserAgent) && agentB.Contains("Firefox/", StringComparison.Ordinal) && !agentB.Contains("Chrome", StringComparison.Ordinal)
			&& (mA.DefaultRequestHeaders.UserAgent.ToString() != agentB), $"{mA.DefaultRequestHeaders.Accept} | {mB.DefaultRequestHeaders.Accept} | {agentB}");
		Check("market ways: neither asks for a compressed answer (priceoverview answered 429 to every request with Accept-Encoding, 2026-10-13)",
			(mA.DefaultRequestHeaders.AcceptEncoding.Count == 0) && (mB.DefaultRequestHeaders.AcceptEncoding.Count == 0)
			&& (GamerFarm.Core.Browser.MarketHandler().AutomaticDecompression == System.Net.DecompressionMethods.None));
		Check("market ways: the app's own way sends no Accept-Language (with en-US,en;q=0.9 the market answered 429 every time, 2026-10-13)",
			mA.DefaultRequestHeaders.AcceptLanguage.Count == 0);
		bool sentA = false, sentB = false, allAccept;
		lock (sent) {
			sentA = sent.Any(static s => s.Way == 'A');
			sentB = sent.Any(static s => s.Way == 'B');
			allAccept = sent.All(static s => (s.Accept.Length > 0) && (s.Way == 'A' ? s.Agent.StartsWith("gamer.farm/", StringComparison.Ordinal) : s.Agent.Contains("Firefox/", StringComparison.Ordinal)));
		}
		Check("market ways: every request actually sent, either way, carried its Accept header and its own name", sentA && sentB && allAccept);
		gapP.SetValue(null, 0d);

		// 7b. A pause written down by an older version is dropped on the first start of a new one: up to 1.6.9 every request
		// was refused for want of an Accept header, and 1.7.0 sat out the twelve-hour pause those refusals had built up.
		{
			FieldInfo vpRememberedF = typeof(GamerFarm.Core.Limiters).GetField("_remembered", All)!;
			string vpBackoffFile = Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "backoff.json");
			string vpMe = GamerFarm.Build.Version;
			long vpHoursAhead = DateTime.UtcNow.AddHours(9).Ticks;

			// What a restart does: the file is all there is - read afresh, the book's pause loaded from it.
			void vpRestart(params string[] lines) {
				Fresh();
				Directory.CreateDirectory(Path.GetDirectoryName(vpBackoffFile)!);
				File.WriteAllText(vpBackoffFile, string.Join(Environment.NewLine, lines));
				lock (typeof(GamerFarm.Core.Limiters).GetField("RememberGate", All)!.GetValue(null)!) {
					vpRememberedF.SetValue(null, null);
				}
				F("_coolLoaded").SetValue(null, false);
				F("_coolUntil").SetValue(null, DateTime.MinValue);
				F("_coolSeconds").SetValue(null, 0);
				F("_way").SetValue(null, 0);
				F("_goodWay").SetValue(null, 0);
				pb.GetMethod("LoadCool", All)!.Invoke(null, []);
			}

			// The very file 1.6.9 left behind: the market at the twelve-hour step, another host's own wait, the way kept.
			vpRestart($"market|{vpHoursAhead}|720", $"{host}|{vpHoursAhead}|60", $"market-way|{DateTime.UtcNow.Ticks}|1");
			bool vpDropped = (GamerFarm.PriceBook.PausedUntil == null) && (Field<int>("_coolSeconds") == 0) && !Field<bool>("_saidRefused") && (GamerFarm.PriceBook.Stale == null);
			bool vpHostKept = GamerFarm.Core.Limiters.Remembered(host) is { Minutes: 60 } vpHk && (vpHk.Until.Ticks == vpHoursAhead);
			bool vpWayKept = (Field<int>("_way") == 1) && (Field<int>("_goodWay") == 1);
			string vpAfterDrop = File.ReadAllText(vpBackoffFile);
			Check("market pause: one saved by 1.6.9 (no version on it) is dropped on load - other hosts' waits and the way that answered are kept",
				vpDropped && vpHostKept && vpWayKept && !vpAfterDrop.Contains($"market|{vpHoursAhead}", StringComparison.Ordinal) && vpAfterDrop.Contains($"{host}|{vpHoursAhead}|60", StringComparison.Ordinal),
				vpAfterDrop.Replace(Environment.NewLine, " ; "));

			// ...and pricing asks straight away. The host's own wait is lifted here so only the market's is being tested.
			OpenHost();
			answer = (_, r) => Price(r);
			lock (sent) sent.Clear();
			bool vpAskedNow = await PriceAll((730, $"Old Pause {tag}"));
			Check("market pause: after an older version's pause is dropped, pricing asks the market right away",
				vpAskedNow && (sent.Count == 1) && (Known(730, $"Old Pause {tag}") == 1.23m), Ways());

			// Refused at once: the ladder starts again from its bottom step, not from where 1.6.9 left it.
			vpRestart($"market|{vpHoursAhead}|720");
			answer = (_, _) => Status(429);
			lock (sent) sent.Clear();
			await PriceAll((730, $"Old Pause Refused {tag}"));
			Check("market pause: refused straight after the dropped pause - the ladder starts from 90 seconds, written down with this version",
				(Field<int>("_coolSeconds") == 90) && (GamerFarm.Core.Limiters.RememberedBy("market").By == vpMe) && File.ReadAllText(vpBackoffFile).Contains($"|{vpMe}", StringComparison.Ordinal),
				$"{Field<int>("_coolSeconds")} / {Ways()}");

			// Another version's stamp - older or newer - is dropped the same way.
			vpRestart($"market|{vpHoursAhead}|720|1.7.0-not-this");
			Check("market pause: one written by a different version is dropped too", (GamerFarm.PriceBook.PausedUntil == null) && (Field<int>("_coolSeconds") == 0));

			// This version's own pause binds a restart, exactly as before.
			vpRestart($"market|{vpHoursAhead}|720|{vpMe}");
			answer = (_, r) => Price(r);
			lock (sent) sent.Clear();
			bool vpHeldOwn = !await PriceAll((730, $"Own Pause {tag}"));
			Check("market pause: one written by this same version still holds after a restart - nothing asked, the refusal remembered",
				vpHeldOwn && (sent.Count == 0) && (GamerFarm.PriceBook.PausedUntil is { } vpOwnUntil) && (vpOwnUntil.Ticks == vpHoursAhead)
				&& (Field<int>("_coolSeconds") == 720 * 60) && Field<bool>("_saidRefused"), Ways());

			// The new line format: written, read back from the file, the same - and a host's line stays the old three fields.
			DateTime vpUntil = new(DateTime.UtcNow.AddMinutes(37).Ticks, DateTimeKind.Utc);
			vpRestart();
			GamerFarm.Core.Limiters.Remember("market", vpUntil, 15, vpMe);
			GamerFarm.Core.Limiters.Remember(host, vpUntil, 4);
			string vpWritten = File.ReadAllText(vpBackoffFile);
			lock (typeof(GamerFarm.Core.Limiters).GetField("RememberGate", All)!.GetValue(null)!) {
				vpRememberedF.SetValue(null, null);
			}
			var vpBack = GamerFarm.Core.Limiters.RememberedBy("market");
			var vpHostBack = GamerFarm.Core.Limiters.RememberedBy(host);
			Check("market pause: the versioned line round-trips - until, minutes and version - and a host's line keeps no version",
				(vpBack.Until == vpUntil) && (vpBack.Minutes == 15) && (vpBack.By == vpMe) && (vpHostBack.Until == vpUntil) && (vpHostBack.Minutes == 4) && (vpHostBack.By == null)
				&& vpWritten.Contains($"market|{vpUntil.Ticks}|15|{vpMe}", StringComparison.Ordinal) && vpWritten.Contains($"{host}|{vpUntil.Ticks}|4", StringComparison.Ordinal)
				&& !vpWritten.Contains($"{host}|{vpUntil.Ticks}|4|", StringComparison.Ordinal), vpWritten.Replace(Environment.NewLine, " ; "));
			Fresh();
		}

		// 8. Old prices while the market refuses: the book says from when, and when it asks again - the tile and the command too.
		Fresh();
		pb.GetMethod("Remember", All)!.Invoke(null, [(uint) 730, $"Stale Thing {tag}", 2.50m]);
		Check("stale prices: no word of old prices while the market answers", GamerFarm.PriceBook.Stale == null);
		F("_coolUntil").SetValue(null, DateTime.UtcNow.AddMinutes(2));   // Steam's own trouble (a 500): a pause, but no refusal
		bool notForTrouble = GamerFarm.PriceBook.Stale == null;
		DateTime retry = DateTime.UtcNow.AddMinutes(45);
		F("_coolSeconds").SetValue(null, 300);
		F("_coolUntil").SetValue(null, retry);
		var stale = GamerFarm.PriceBook.Stale;
		Check("stale prices: refused both ways and pausing - the newest price's time and when the market is asked again",
			notForTrouble && (stale is { } st) && (Math.Abs((st.From - DateTime.UtcNow).TotalSeconds) < 5) && (st.RetryAt == retry), stale?.ToString() ?? "null");

		var mgr = new GamerFarm.Core.BotManager(new GamerFarm.Config.GlobalConfig { WebEnabled = false, MarketGapSeconds = 8 });
		var bots = (System.Collections.Concurrent.ConcurrentDictionary<string, GamerFarm.Core.Bot>) typeof(GamerFarm.Core.BotManager).GetField("_bots", All)!.GetValue(mgr)!;
		var holder = new GamerFarm.Core.Bot("stale-holder", new GamerFarm.Config.BotConfig());
		bots["stale-holder"] = holder;
		typeof(GamerFarm.Core.Bot).GetProperty("State")!.SetValue(holder, GamerFarm.Core.BotState.Online);   // signed in, so being priced
		Directory.CreateDirectory(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state"));
		File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "invvalue-stale-holder.json"), System.Text.Json.JsonSerializer.Serialize(new {
			ReadAt = DateTime.UtcNow.Ticks,
			Games = new object[] { new { App = 730, Game = "Stale Game", Items = new Dictionary<string, int[]> { [$"Stale Thing {tag}"] = [1, 5], [$"Unpriced Thing {tag}"] = [1, 5] } } }
		}));
		Type invT = typeof(GamerFarm.Core.InventoryValue);
		invT.GetMethod("LoadSnapshot", All)!.Invoke(holder.Inventory, [TimeSpan.FromHours(6)]);
		invT.GetMethod("Recount", All)!.Invoke(holder.Inventory, []);

		// A stopped account holding two items nothing has priced: it isn't pricing anything, so they aren't "being priced".
		var stopped = new GamerFarm.Core.Bot("stale-stopped", new GamerFarm.Config.BotConfig());
		bots["stale-stopped"] = stopped;
		File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "invvalue-stale-stopped.json"), System.Text.Json.JsonSerializer.Serialize(new {
			ReadAt = DateTime.UtcNow.Ticks,
			Games = new object[] { new { App = 730, Game = "Stale Game", Items = new Dictionary<string, int[]> { [$"Stopped Thing {tag}"] = [1, 5], [$"Stopped Other {tag}"] = [2, 5] } } }
		}));
		invT.GetMethod("LoadSnapshot", All)!.Invoke(stopped.Inventory, [TimeSpan.FromHours(6)]);
		invT.GetMethod("Recount", All)!.Invoke(stopped.Inventory, []);
		F("_coolUntil").SetValue(null, retry);   // the manager's settings don't lift it
		string inventory = await Commands.RunAsync(mgr, "inventory stale-holder");
		// As the command writes them: the time today, the date too past midnight (45 minutes ahead can be tomorrow).
		static string StaleStamp(DateTime utc) {
			DateTime local = utc.ToLocalTime();

			return local.ToString(local.Date == DateTime.Today ? "HH:mm" : "yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
		}
		string expected = $"prices from {StaleStamp(stale!.Value.From)} · Steam's market isn't answering, trying again at {StaleStamp(retry)}";
		Check("stale prices: 'inventory' says from when the prices are and when the market is asked again",
			(holder.Inventory.Pending > 0) && inventory.Contains(expected, StringComparison.Ordinal) && inventory.Contains("$2.50", StringComparison.Ordinal), inventory);

		string stoppedText = await Commands.RunAsync(mgr, "inventory stale-stopped");
		string allText = await Commands.RunAsync(mgr, "inventory all");
		bool stoppedOut = (stopped.Inventory.Pending == 2) && (stopped.Inventory.Pricing == 0) && (stopped.Inventory.Waiting().Count == 0) && (stopped.Inventory.RequestsLeft == 0);
		Check("stopped account: its items leave the waiting totals - not 'still being priced' in 'inventory', alone or with the rest",
			stoppedOut && !stoppedText.Contains("still being priced", StringComparison.Ordinal) && !stoppedText.Contains("prices from", StringComparison.Ordinal)
			&& allText.Contains("all: $2.50   (1 still being priced", StringComparison.Ordinal) && (holder.Inventory.Pricing == 1),
			$"{stoppedText} || {allText}");
		typeof(GamerFarm.Core.Bot).GetProperty("State")!.SetValue(stopped, GamerFarm.Core.BotState.Online);
		Check("stopped account: back online, its items are being priced again", (stopped.Inventory.Pricing == 2) && (stopped.Inventory.Waiting().Count == 2), $"{stopped.Inventory.Pricing}");
		typeof(GamerFarm.Core.Bot).GetProperty("State")!.SetValue(stopped, GamerFarm.Core.BotState.Stopped);
		Check("stopped account: the dashboard counts what's being priced the same way - the fleet from Waiting(), each account from Pricing",
			Src(Path.Combine("Web", "WebHost.cs")).Contains("InventoryPending = b.Inventory.Pricing,", StringComparison.Ordinal)
			&& Src(Path.Combine("Web", "WebHost.cs")).Contains("SelectMany(static b => b.Inventory.Waiting())", StringComparison.Ordinal)
			&& Src("Commands.cs").Contains("bot.Inventory.Pricing > 0 ?", StringComparison.Ordinal));
		typeof(GamerFarm.Core.Bot).GetProperty("State")!.SetValue(holder, GamerFarm.Core.BotState.Stopped);

		string appJs = Src(Path.Combine("wwwroot", "app.js"));
		Check("stale prices: the tile says the same - from when, and when it tries again - on the fleet tile and each account's line",
			appJs.Contains("if (stale) return tf(\"prices from {0} · Steam's market isn't answering, trying again at {1}\", stamp(stale.From), clock(stale.RetryAt));", StringComparison.Ordinal)
			&& appJs.Contains("state.InventoryPausedUntil, state.InventoryStale) : ''", StringComparison.Ordinal)
			&& appJs.Contains("b.InventoryEtaSeconds, state.InventoryPausedUntil, state.InventoryStale))", StringComparison.Ordinal)
			&& Src(Path.Combine("Web", "WebHost.cs")).Contains("InventoryStale = PriceBook.Stale is { } stale ? new { stale.From, stale.RetryAt } : null,", StringComparison.Ordinal));
	} finally {
		Fresh();
		F("_checkFirst").SetValue(null, true);
		Quiet();
		F("Http").SetValue(null, httpBefore);
		F("HttpB").SetValue(null, httpBBefore);
		gapP.SetValue(null, null);
		GamerFarm.Config.Live.Global = liveBefore;
		typeof(GamerFarm.Core.BotManager).GetProperty("Instance", All)?.SetValue(null, hostBefore);
		GamerFarm.Config.ConfigStore.UseRoot(realRoot);

		try {
			Directory.Delete(tmpRoot, true);
		} catch (IOException) {
		}
	}
}

// ── one item the market can't price never holds up the queue: twice no use in a row and it is set aside ───────────────
internal static async Task Block163Async() {
	const BindingFlags All = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
	Type pb = typeof(GamerFarm.PriceBook);
	string realRoot = GamerFarm.Config.ConfigStore.Root;
	GamerFarm.Config.GlobalConfig liveBefore = GamerFarm.Config.Live.Global;
	string tmpRoot = Path.Combine(Path.GetTempPath(), "nf-aside-" + Guid.NewGuid().ToString("N"));
	FieldInfo F(string n) => pb.GetField(n, All)!;
	T Field<T>(string n) => (T) F(n).GetValue(null)!;
	PropertyInfo gapP = pb.GetProperty("GapForTests", All)!;
	object httpBefore = F("Http").GetValue(null)!, httpBBefore = F("HttpB").GetValue(null)!;
	string host = GamerFarm.Core.WebSession.Community.Host;
	string tag = Guid.NewGuid().ToString("N")[..6];
	System.Collections.IDictionary troubled = (System.Collections.IDictionary) F("Troubled").GetValue(null)!;
	System.Collections.IDictionary cache = (System.Collections.IDictionary) F("Cache").GetValue(null)!;
	string KeyOf(uint app, string hash) => $"{app}/{GamerFarm.PriceBook.CurrencyId}/{hash}";
	(int Fails, long Until, int Times)? Trouble(uint app, string hash) {
		lock (troubled) {
			return troubled.Contains(KeyOf(app, hash)) ? ((int, long, int)) troubled[KeyOf(app, hash)]! : null;
		}
	}
	void Expire(string key) {
		lock (troubled) {
			var (fails, _, times) = ((int, long, int)) troubled[key]!;
			troubled[key] = (fails, DateTimeOffset.UtcNow.AddSeconds(-1).ToUnixTimeSeconds(), times);
		}
	}
	double HoursAside(uint app, string hash) => Trouble(app, hash) is { } t ? (DateTimeOffset.FromUnixTimeSeconds(t.Until) - DateTimeOffset.UtcNow).TotalHours : 0;

	void Fresh() {
		((System.Collections.IDictionary) typeof(GamerFarm.Core.Limiters).GetField("WebBackoff", All)!.GetValue(null)!).Remove(host);
		GamerFarm.Core.Limiters.Remember(host, DateTime.MinValue, 0);
		F("_coolLoaded").SetValue(null, true);
		F("_coolUntil").SetValue(null, DateTime.MinValue);
		F("_coolSeconds").SetValue(null, 0);
		F("_saidRefused").SetValue(null, false);
		F("_way").SetValue(null, 0);
		F("_goodWay").SetValue(null, 0);
		F("_refusedInRow").SetValue(null, 0);
		F("_checkFirst").SetValue(null, false);
		F("_searchOffUntil").SetValue(null, DateTime.MinValue);
		F("_searchOffMinutes").SetValue(null, 0);
		F("_searchDoubt").SetValue(null, -1);
		Array.Fill((DateTime[]) F("AnsweredAt").GetValue(null)!, DateTime.MinValue);
		((System.Collections.IDictionary) F("Suspects").GetValue(null)!).Clear();
		F("_marketDown").SetValue(null, false);
		GamerFarm.Core.Limiters.Remember("market", DateTime.MinValue, 0);
	}

	// The pretend market, both ways: each item's single lookup answers as `trouble` says, else $1.23; a search answers
	// `searchJson`. Every request is noted. Nothing reaches Steam.
	Dictionary<string, Func<HttpResponseMessage>> trouble = new(StringComparer.Ordinal);
	string? searchJson = null;
	List<string> asked = [];
	HttpResponseMessage Json(string json) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(json) };
	HttpResponseMessage Answer(HttpRequestMessage r) {
		string path = SteamSearch.Path(r);
		string query = Uri.UnescapeDataString(SteamSearch.Query(r));
		lock (asked) asked.Add(path.StartsWith("/market/search", StringComparison.Ordinal) ? "search" : query[(query.IndexOf("market_hash_name=", StringComparison.Ordinal) + 17)..]);
		if (path.StartsWith("/market/search", StringComparison.Ordinal)) {
			return Json(searchJson ?? """{"success":true,"pagesize":10,"total_count":0,"results":[]}""");
		}
		string hash = query[(query.IndexOf("market_hash_name=", StringComparison.Ordinal) + 17)..];
		return trouble.TryGetValue(hash, out Func<HttpResponseMessage>? bad) ? bad() : Json("""{"success":true,"lowest_price":"$1.23","median_price":"$1.20"}""");
	}
	FakePing fake = new((request, _) => Task.FromResult(Answer(request)));
	Task<bool> Sweep(params (uint, string)[] wanted) => GamerFarm.PriceBook.PriceAsync([.. wanted], 100, CancellationToken.None);
	bool Due(uint app, string hash) => GamerFarm.PriceBook.NeedsRefresh(app, hash);
	void TimePasses() => F("_coolUntil").SetValue(null, DateTime.MinValue);   // the 2-minute pause after a 500 is over
	HttpResponseMessage Status(int code) => new((System.Net.HttpStatusCode) code);

	try {
		GamerFarm.Config.ConfigStore.UseRoot(tmpRoot);
		GamerFarm.Config.Live.Global = new GamerFarm.Config.GlobalConfig { MarketGapSeconds = 8, WebRequestGapMs = 0 };
		gapP.SetValue(null, 0d);
		F("Http").SetValue(null, new HttpClient(fake));
		F("HttpB").SetValue(null, new HttpClient(fake));

		// 1. A 500 for one item, every time: the first sweep stops on it (and pauses two minutes) - nothing counted against
		// it yet, it may be the whole market. The next asks something else first, which is answered: then the item's 500
		// counts, it fails again, and it is set aside with everything behind it priced in the same sweep - no pause.
		Fresh();
		string bad = $"Aside Broken {tag}";
		(uint, string)[] line = [(730, bad), (730, $"Aside Fine One {tag}"), (730, $"Aside Fine Two {tag}"), (730, $"Aside Fine Three {tag}")];
		trouble[bad] = () => Status(500);
		bool first = await Sweep(line);
		bool firstPaused = GamerFarm.PriceBook.PausedUntil != null;
		bool notYet = Due(730, bad) && (Trouble(730, bad) == null) && line.Skip(1).All(q => Due(q.Item1, q.Item2));
		TimePasses();
		bool second = await Sweep(line);
		Check("set aside: a 500 for one item - the first sweep stops on it, the second sets it aside and prices the rest in the SAME sweep, no pause",
			!first && firstPaused && notYet && second && !Due(730, bad) && line.Skip(1).All(q => GamerFarm.PriceBook.Known(q.Item1, q.Item2) == 1.23m)
			&& (GamerFarm.PriceBook.PausedUntil == null) && (GamerFarm.PriceBook.Known(730, bad) == null) && (HoursAside(730, bad) is > 5.9 and <= 6.01),
			$"first={first} paused={firstPaused} notYet={notYet} second={second} aside={HoursAside(730, bad):0.00}h");

		// 2. "null", a bare number, a page with no prices in it: answers about the item with nothing in them - twice sets it aside.
		Fresh();
		string nul = $"Aside Null {tag}", empty = $"Aside Number {tag}", junk = $"Aside Junk {tag}", fine = $"Aside Fine Four {tag}";
		trouble[nul] = () => Json("null");
		trouble[empty] = () => Json("42");
		trouble[junk] = () => Json("not json at all");
		(uint, string)[] odd = [(730, nul), (730, empty), (730, junk), (730, fine)];
		int sweeps = 0;
		List<int> dueAfter = [];
		while ((sweeps < 20) && odd.Any(o => Due(o.Item1, o.Item2))) {
			await Sweep(odd);
			sweeps++;
			dueAfter.Add(odd.Count(o => Due(o.Item1, o.Item2)));
		}
		Check("set aside: \"null\", a bare number, or no price in it - set aside after twice, the rest priced; 3 bad items, 4 sweeps",
			(sweeps == 4) && new[] { nul, empty, junk }.All(h => !Due(730, h) && (Trouble(730, h)?.Times == 1) && (GamerFarm.PriceBook.Known(730, h) == null))
			&& (GamerFarm.PriceBook.Known(730, fine) == 1.23m) && (GamerFarm.PriceBook.PausedUntil == null), $"{sweeps} sweeps, due after each: {string.Join(",", dueAfter)}");

		// "No lowest listing": nobody sells it - worth nothing, kept like any price, never set aside or asked again.
		Fresh();
		string unsold = $"Aside Unsold {tag}";
		trouble[unsold] = () => Json("""{"success":true,"volume":"0"}""");
		lock (asked) asked.Clear();
		bool unsoldDone = await Sweep((730, unsold));
		bool unsoldAgain = await Sweep((730, unsold));
		Check("set aside: no lowest listing is a price of nothing - not due again, never set aside, asked once",
			unsoldDone && unsoldAgain && (GamerFarm.PriceBook.Known(730, unsold) == 0m) && !Due(730, unsold) && (Trouble(730, unsold) == null) && (asked.Count == 1),
			$"{asked.Count} asked");

		// A search with no results list, twice: its items are priced one at a time instead - not each one stuck in turn.
		Fresh();
		searchJson = """{"success":true}""";
		(uint, string)[] cards = [.. Enumerable.Range(0, 3).Select(i => ((uint) 753, $"8800-Aside{i}{tag} (Trading Card)"))];
		lock (asked) asked.Clear();
		bool s1 = await Sweep(cards);
		bool s2 = await Sweep(cards);
		List<string> searchRun;
		lock (asked) searchRun = [.. asked];
		List<(uint App, string Hash)> cardList = [.. Enumerable.Range(0, 3).Select(i => ((uint) 753, $"8800-Est{i}{tag} (Trading Card)"))];
		Check("set aside: a search with no results list twice - set aside, its items priced one at a time in the same sweep, and counted one each",
			!s1 && s2 && (searchRun.Count(static a => a == "search") == 2) && (searchRun.Count == 5) && cards.All(c => GamerFarm.PriceBook.Known(c.Item1, c.Item2) == 1.23m)
			&& (GamerFarm.PriceBook.NextAsk(cardList).Search == null) && (GamerFarm.PriceBook.RequestsFor(cardList) == 3),
			string.Join(" ", searchRun));
		searchJson = null;

		// 3. Back after its time: asked again, and an answer forgets the trouble. Failing again once back: a day, at once.
		Fresh();
		Expire(KeyOf(730, nul));
		trouble.Remove(nul);
		bool cameBack = Due(730, nul);
		await Sweep((730, nul));
		bool cleared = (GamerFarm.PriceBook.Known(730, nul) == 1.23m) && (Trouble(730, nul) == null);
		Expire(KeyOf(730, bad));
		bool badBack = Due(730, bad);
		string after = $"Aside Fine Five {tag}";
		bool goesOn = await Sweep((730, bad), (730, after));
		Check("set aside: back once its time is up - an answer clears it; failing again once back sets it aside a day at once, the rest still priced",
			cameBack && cleared && badBack && goesOn && !Due(730, bad) && (Trouble(730, bad)?.Times == 2) && (HoursAside(730, bad) is > 23.9 and <= 24.01)
			&& (GamerFarm.PriceBook.Known(730, after) == 1.23m), $"{HoursAside(730, bad):0.00}h, times {Trouble(730, bad)?.Times}");

		// 4. A 429 is the market's limit, never the item's: sweep after sweep refused both ways, nothing is marked.
		Fresh();
		string limited = $"Aside Limited {tag}";
		trouble[limited] = () => Status(429);
		for (int i = 0; i < 5; i++) {
			F("_coolUntil").SetValue(null, DateTime.MinValue);
			await Sweep((730, limited));
		}
		trouble[limited] = () => Status(403);
		F("_coolUntil").SetValue(null, DateTime.MinValue);
		await Sweep((730, limited));
		Check("set aside: a 429 (or 403) never marks the item - the pause's business; it is still due, nothing counted against it",
			Due(730, limited) && (Trouble(730, limited) == null) && (Field<int>("_coolSeconds") > 0), $"{Trouble(730, limited)}");

		// 5. The queue always gets on: a mix of bad and good - every sweep after the first either prices or sets aside
		// something, never two in a row without, until nothing is due. The 500s and empty answers too: each fails while
		// the market answers the good items between them.
		Fresh();
		Func<HttpResponseMessage>[] kinds = [() => Status(500), () => Status(502), () => Json("null"), () => Json(""), () => Json("[1,2]")];
		List<(uint, string)> mix = [];
		for (int i = 0; i < 15; i++) {
			string h = $"Aside Mix {i} {tag}";
			mix.Add((730, h));
			if (i % 3 != 2) trouble[h] = kinds[i % kinds.Length];
		}
		int stuck = 0, worstStuck = 0, rounds = 0, was = mix.Count;
		while ((rounds < 40) && mix.Any(m => Due(m.Item1, m.Item2))) {
			TimePasses();
			await Sweep([.. mix]);
			rounds++;
			int now = mix.Count(m => Due(m.Item1, m.Item2));
			stuck = now < was ? 0 : stuck + 1;
			worstStuck = Math.Max(worstStuck, stuck);
			was = now;
		}
		int badCount = mix.Count(m => trouble.ContainsKey(m.Item2));
		// Two 500s at the head of the queue cost two sweeps before anything is answered: neither is blamed until then.
		Check("set aside: the queue always gets on - never more than two sweeps in a row without progress, done in at most two sweeps per bad item",
			!mix.Any(m => Due(m.Item1, m.Item2)) && (worstStuck <= 2) && (rounds <= (2 * badCount) + 1)
			&& mix.Where(m => !trouble.ContainsKey(m.Item2)).All(m => GamerFarm.PriceBook.Known(m.Item1, m.Item2) == 1.23m),
			$"{rounds} sweeps for {badCount} bad, worst {worstStuck} without progress");

		// 6. Remembered across a restart, in the price book's own file.
		// 2.1.0: the book's file and its journal (see CacheJournal) - the new lines are in the journal.
		string file = Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "prices.json");
		GamerFarm.PriceBook.Save();
		GamerFarm.Core.CacheJournal.WriteAll();   // 2.1.1: the lines wait for the round of saves - a restart's way out writes them
		string saved = (File.Exists(file) ? File.ReadAllText(file) : "") + (File.Exists(Path.ChangeExtension(file, ".journal")) ? File.ReadAllText(Path.ChangeExtension(file, ".journal")) : "");
		var keep = Trouble(730, bad);
		lock (troubled) troubled.Clear();
		F("_loaded").SetValue(null, false);
		pb.GetMethod("Load", All)!.Invoke(null, []);
		Check("set aside: remembered across a restart, in the price book's file - and still not due",
			saved.Contains($"\"aside/{KeyOf(730, bad)}\"", StringComparison.Ordinal) && (Trouble(730, bad) is { } back) && (back.Until == keep?.Until) && (back.Times == 2)
			&& !Due(730, bad) && !cache.Contains($"aside/{KeyOf(730, bad)}"), $"{Trouble(730, bad)}");

		// 7. Off the "still to price" count: an account holding one item the market can't price and one it can ends at 0.
		Fresh();
		string held1 = $"Aside Held Bad {tag}", held2 = $"Aside Held Good {tag}";
		trouble[held1] = () => Json("null");
		var holder = new GamerFarm.Core.Bot("aside-holder", new GamerFarm.Config.BotConfig());
		Directory.CreateDirectory(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state"));
		File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "invvalue-aside-holder.json"), System.Text.Json.JsonSerializer.Serialize(new {
			ReadAt = DateTime.UtcNow.Ticks,
			Games = new object[] { new { App = 730, Game = "Aside Game", Items = new Dictionary<string, int[]> { [held1] = [1, 5], [held2] = [1, 5] } } }
		}));
		Type invT = typeof(GamerFarm.Core.InventoryValue);
		invT.GetMethod("LoadSnapshot", All)!.Invoke(holder.Inventory, [TimeSpan.FromHours(6)]);
		invT.GetMethod("Recount", All)!.Invoke(holder.Inventory, []);
		int pendingBefore = holder.Inventory.Pending;
		await Sweep((730, held1), (730, held2));
		int pendingMid = holder.Inventory.Pending;
		await Sweep((730, held1), (730, held2));
		int pendingAfter = holder.Inventory.Pending, requestsAfter = holder.Inventory.RequestsLeft;
		invT.GetMethod("Recount", All)!.Invoke(holder.Inventory, []);
		Check("set aside: off the \"still to price\" count at once, and after a recount - the tile never waits on it",
			(pendingBefore == 2) && (pendingMid == 2) && (pendingAfter == 0) && (requestsAfter == 0) && (holder.Inventory.Pending == 0) && (holder.Inventory.Total == 1.23m),
			$"{pendingBefore} -> {pendingMid} -> {pendingAfter} / {holder.Inventory.Pending}, total {holder.Inventory.Total}");
		var historyPoints = (System.Collections.IDictionary) typeof(GamerFarm.Core.InventoryHistory).GetField("Points", All)!.GetValue(null)!;
		bool Banked(string bot) => historyPoints.Contains(bot);
		Check("set aside: an item set aside before it was ever priced keeps the total out of the history - it isn't worth $0, it isn't known",
			!Banked("aside-holder"), $"{holder.Inventory.Total}");

		// 8. Steam's maintenance: every request answers 503 or nothing, whatever it asks about. Twelve sweeps of it set
		// nothing aside - not the knife first, not anything - and save no point in the history. Once it answers again,
		// everything is priced and nothing has been counted against.
		Fresh();
		string[] outage = [$"★ Aside Knife {tag}", .. Enumerable.Range(0, 12).Select(i => $"Aside Case {i} {tag}")];
		for (int i = 0; i < outage.Length; i++) {
			trouble[outage[i]] = i % 2 == 0 ? () => Status(503) : () => Json("");
		}
		var outageHolder = new GamerFarm.Core.Bot("outage-holder", new GamerFarm.Config.BotConfig());
		File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "invvalue-outage-holder.json"), System.Text.Json.JsonSerializer.Serialize(new {
			ReadAt = DateTime.UtcNow.Ticks,
			Games = new object[] { new { App = 730, Game = "Outage Game", Items = outage.ToDictionary(static h => h, static h => new[] { 1, h.StartsWith('★') ? 0 : 5 }) } }
		}));
		invT.GetMethod("LoadSnapshot", All)!.Invoke(outageHolder.Inventory, [TimeSpan.FromHours(6)]);
		invT.GetMethod("Recount", All)!.Invoke(outageHolder.Inventory, []);
		lock (asked) asked.Clear();
		for (int i = 0; i < 12; i++) {
			TimePasses();
			await Sweep([.. outage.Select(static h => ((uint) 730, h))]);
		}
		invT.GetMethod("Recount", All)!.Invoke(outageHolder.Inventory, []);
		int outageAsked;
		lock (asked) outageAsked = asked.Count;
		Check("set aside: 12 sweeps of 503s and empty answers - nothing set aside, nothing counted against any item, one request a sweep",
			outage.All(h => Due(730, h) && (Trouble(730, h) == null)) && (outageAsked == 12) && (outageHolder.Inventory.Pending == 13),
			$"{outageAsked} asked, aside: {string.Join(", ", outage.Where(h => !Due(730, h)))}");
		Check("set aside: ...and no point saved in the history while it lasts", !Banked("outage-holder"));
		foreach (string h in outage) {
			trouble.Remove(h);
		}
		TimePasses();
		bool outageOver = await Sweep([.. outage.Select(static h => ((uint) 730, h))]);
		invT.GetMethod("Recount", All)!.Invoke(outageHolder.Inventory, []);
		Check("set aside: once the market answers again everything is priced, nothing was counted against, and the real total is banked",
			outageOver && outage.All(h => (GamerFarm.PriceBook.Known(730, h) == 1.23m) && (Trouble(730, h) == null)) && (outageHolder.Inventory.Pending == 0)
			&& Banked("outage-holder"), $"{outageHolder.Inventory.Total}");
	} finally {
		Fresh();
		F("_checkFirst").SetValue(null, true);
		F("Http").SetValue(null, httpBefore);
		F("HttpB").SetValue(null, httpBBefore);
		gapP.SetValue(null, null);
		lock (troubled) troubled.Clear();
		F("_coolUntil").SetValue(null, DateTime.MinValue);
		GamerFarm.Config.Live.Global = liveBefore;
		GamerFarm.Config.ConfigStore.UseRoot(realRoot);

		try {
			Directory.Delete(tmpRoot, true);
		} catch (IOException) {
		}
	}
}

// ── freegames: the free-games look on demand, against a pretend store and change feed ───────────────────────────────
internal static async Task Block164Async() {
	const BindingFlags AnyInst = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
	const BindingFlags AnyStatic = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
	Type fgT = typeof(GamerFarm.Modules.FreeGames);
	PropertyInfo fetchP = fgT.GetProperty("Fetch", AnyStatic)!, claimP = fgT.GetProperty("Claim", AnyStatic)!, pausesP = fgT.GetProperty("NoPauses", AnyStatic)!;
	object? fetchBefore = fetchP.GetValue(null), claimBefore = claimP.GetValue(null);
	FieldInfo giveawaysF = fgT.GetField("_giveaways", AnyStatic)!;
	var verdicts = (IDictionary) fgT.GetField("Verdicts", AnyStatic)!.GetValue(null)!;
	Type picsT = typeof(GamerFarm.Modules.FreeGames).Assembly.GetType("GamerFarm.Core.PicsWatch")!;
	var picsFound = (IDictionary) picsT.GetField("Found", AnyStatic)!.GetValue(null)!;
	Type candT = picsT.GetNestedType("Candidate", AnyStatic)!;
	string realRoot = GamerFarm.Config.ConfigStore.Root;
	string tmpRoot = Path.Combine(Path.GetTempPath(), "nf-freegames-" + Guid.NewGuid().ToString("N"));
	Directory.CreateDirectory(Path.Combine(tmpRoot, "config", "state"));
	GamerFarm.Config.ConfigStore.UseRoot(tmpRoot);
	List<GamerFarm.Core.Bot> made = [];

	// The store, as the module asks it: its giveaway search, and each app's details and packages. Made-up apps, high numbers.
	string search = "";
	Dictionary<string, string> store = new(StringComparer.Ordinal) {
		["3999001|basic"] = """{"3999001":{"success":true,"data":{"type":"game","name":"Fake Giveaway","is_free":false,"price_overview":{"discount_percent":100}}}}""",
		["3999001|packages"] = """{"3999001":{"success":true,"data":{"package_groups":[{"subs":[{"packageid":5999001,"price_in_cents_with_discount":0}]}]}}}""",
		["3999002|basic"] = """{"3999002":{"success":true,"data":{"type":"dlc","name":"Fake Supporter Pack","fullgame":{"appid":"3999003","name":"Fake Base"},"is_free":false,"price_overview":{"discount_percent":100}}}}""",
		["3999003|basic"] = """{"3999003":{"success":true,"data":{"type":"game","name":"Fake Base","is_free":false,"price_overview":{"discount_percent":0}}}}""",
		["3999004|basic"] = """{"3999004":{"success":true,"data":{"type":"game","name":"Fake Feed Game","is_free":false,"price_overview":{"discount_percent":100}}}}"""
	};
	int asked = 0;
	Task<string?> FakeStore(string url, CancellationToken ct) {
		Interlocked.Increment(ref asked);

		if (url.Contains("/search/results/", StringComparison.Ordinal)) {
			return Task.FromResult<string?>(search);
		}

		string app = System.Text.RegularExpressions.Regex.Match(url, @"appids=(\d+)").Groups[1].Value;
		string kind = url.Contains("filters=packages", StringComparison.Ordinal) ? "packages" : "basic";

		return Task.FromResult<string?>(store.TryGetValue(app + "|" + kind, out string? json) ? json : "{\"" + app + "\":{\"success\":false}}");
	}
	string Search(params uint[] apps) => System.Text.Json.JsonSerializer.Serialize(new {
		success = 1, results_html = string.Concat(apps.Select(static a => $"<a href=\"https://store.example/app/{a}/\" data-ds-appid=\"{a}\">x</a>")), total_count = apps.Length
	}, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });   // as the store sends it: \" and no <

	List<(string Bot, uint Id, bool App)> claims = [];
	// An account named here gets no usable answer to a claim - put off for hours, as a real one is.
	HashSet<string> noAnswer = new(StringComparer.Ordinal);
	// ...and this one's web sign-in drops while its claim is out.
	string dropWebOf = "";
	Task<GamerFarm.Modules.FreeGames.ClaimResult> FakeClaim(GamerFarm.Core.Bot b, uint id, bool app, CancellationToken ct) {
		lock (claims) {
			claims.Add((b.Name, id, app));
		}

		if (b.Name == dropWebOf) {
			typeof(GamerFarm.Core.WebSession).GetProperty("Ready")!.SetValue(typeof(GamerFarm.Core.Bot).GetProperty("Web", AnyInst)!.GetValue(b), false);
		}

		return Task.FromResult((b.Name == dropWebOf) || noAnswer.Contains(b.Name)
			? new GamerFarm.Modules.FreeGames.ClaimResult(false, SteamKit2.EPurchaseResultDetail.Timeout, new GamerFarm.Core.Said("no usable answer from Steam"))
			: new GamerFarm.Modules.FreeGames.ClaimResult(true, SteamKit2.EPurchaseResultDetail.NoDetail, default));
	}

	var mgr = new GamerFarm.Core.BotManager(new GamerFarm.Config.GlobalConfig { WebEnabled = false });
	var bots = (System.Collections.Concurrent.ConcurrentDictionary<string, GamerFarm.Core.Bot>) typeof(GamerFarm.Core.BotManager)
		.GetField("_bots", AnyInst)!.GetValue(mgr)!;
	FieldInfo failedF = fgT.GetField("_failed", AnyInst)!, quietF = fgT.GetField("_quietUntil", AnyInst)!, lookingF = fgT.GetField("_looking", AnyInst)!;
	string StateOf(string name) => Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", $"freegames-{name}.json");
	object Candidate(uint sub, uint app) => Activator.CreateInstance(candT, sub, app, DateTime.UtcNow)!;

	GamerFarm.Modules.FreeGames Ready(string name, int claimFree) {
		var b = new GamerFarm.Core.Bot(name, new GamerFarm.Config.BotConfig { ClaimFree = claimFree });
		typeof(GamerFarm.Core.Bot).GetProperty("State")!.SetValue(b, GamerFarm.Core.BotState.Online);
		typeof(GamerFarm.Core.WebSession).GetProperty("Ready")!.SetValue(typeof(GamerFarm.Core.Bot).GetProperty("Web", AnyInst)!.GetValue(b), true);
		var owned = new List<GamerFarm.Core.Library.Entry> { new(730, "CS2", 100, DateTime.MinValue, 0) };
		typeof(GamerFarm.Core.Library).GetField("_games", AnyInst)!.SetValue(b.Library, owned);
		typeof(GamerFarm.Core.Library).GetField("_byApp", AnyInst)!.SetValue(b.Library, owned.ToDictionary(static e => e.AppId));
		typeof(GamerFarm.Core.Library).GetProperty("Ready")!.SetValue(b.Library, true);
		var free = new GamerFarm.Modules.FreeGames(b);
		b.AddModule(free);
		bots[name] = b;
		made.Add(b);

		return free;
	}
	void Fresh() {
		giveawaysF.SetValue(null, (DateTime.MinValue, new List<string>()));
		lock (verdicts) {
			verdicts.Clear();
		}
		lock (claims) {
			claims.Clear();
		}
	}

	try {
		fetchP.SetValue(null, (Func<string, CancellationToken, Task<string?>>) FakeStore);
		claimP.SetValue(null, (Func<GamerFarm.Core.Bot, uint, bool, CancellationToken, Task<GamerFarm.Modules.FreeGames.ClaimResult>>) FakeClaim);
		pausesP.SetValue(null, true);

		// 1. A giveaway on the store list, one in the change feed, and a free DLC of a game the account doesn't have.
		Fresh();
		Ready("fgclaim", GamerFarm.Modules.FreeClaims.GamesAndDlc);
		search = Search(3999001, 3999002);
		lock (picsFound) {
			picsFound[5999004u] = Activator.CreateInstance(candT, 5999004u, 3999004u, DateTime.UtcNow)!;
		}
		string claimed = await Commands.RunAsync(mgr, "freegames fgclaim");
		lock (picsFound) {
			picsFound.Remove(5999004u);
		}
		Check("freegames: claims what's free - the store's giveaway through its free package, the change feed's by its package",
			claimed.Contains("fgclaim: claimed Fake Giveaway, Fake Feed Game", StringComparison.Ordinal)
			&& claims.SequenceEqual([("fgclaim", 5999001u, false), ("fgclaim", 5999004u, false)]), claimed);
		Check("freegames: a DLC free only to owners of its game is said, with the game, and not asked for",
			claimed.Contains("fgclaim: free, but not claimed:", StringComparison.Ordinal)
			&& claimed.Contains("  Fake Supporter Pack - free only to owners of Fake Base", StringComparison.Ordinal)
			&& !claims.Any(static c => c.Id is 3999002 or 3999003), claimed);
		string again = await Commands.RunAsync(mgr, "freegames fgclaim");
		Check("freegames: what it claimed isn't asked for again", (claims.Count == 2) && !again.Contains("fgclaim: claimed", StringComparison.Ordinal), again);

		// 2. Nothing given away.
		Fresh();
		Ready("fgnone", GamerFarm.Modules.FreeClaims.Games);
		search = Search();
		string nothing = await Commands.RunAsync(mgr, "freegames fgnone");
		Check("freegames: nothing free - says so, and claims nothing", (nothing == "fgnone: nothing free right now") && (claims.Count == 0), nothing);

		// 3. "Claim free games" off on the account: asked for, it still looks - games only - and says how to turn it on.
		Fresh();
		Ready("fgoff", GamerFarm.Modules.FreeClaims.Off);
		search = Search(3999001, 3999002);
		string off = await Commands.RunAsync(mgr, "freegames fgoff");
		Check("freegames: with Claim free games off it still claims the game",
			off.Contains("fgoff: claimed Fake Giveaway", StringComparison.Ordinal) && claims.SequenceEqual([("fgoff", 5999001u, false)]), off);
		Check("freegames: ...but games only - the DLC is left, with why",
			off.Contains("  Fake Supporter Pack - it's DLC - only taken with \"Claim free games\" on games and DLC", StringComparison.Ordinal), off);
		Check("freegames: ...and one line on how to turn it on, by the setting's name",
			off.Contains("fgoff: \"Claim free games\" is off, so this looked for games only. To have it look by itself: Settings, fgoff, Free stuff, \"Claim free games\" (or: set fgoff ClaimFree games).", StringComparison.Ordinal), off);

		// 4. Steam's activation window already full: nothing is asked for, and it says until when.
		Fresh();
		var full = Ready("fgfull", GamerFarm.Modules.FreeClaims.Games);
		var window = (List<DateTime>) fgT.GetField("_claims", AnyInst)!.GetValue(full)!;
		DateTime oldest = DateTime.UtcNow.AddMinutes(-60);
		for (int i = 0; i < 20; i++) {
			window.Add(oldest.AddMinutes(i));
		}
		search = Search(3999001);
		string limited = await Commands.RunAsync(mgr, "freegames fgfull");
		Check("freegames: Steam's limit reached - nothing is claimed, and it says when the rest can go",
			(claims.Count == 0) && limited.Contains($"fgfull: Steam's limit: 20 added in the last 90 minutes, so the rest wait until about {Fmt.Clock(oldest.AddMinutes(90))}", StringComparison.Ordinal)
			&& !limited.Contains("nothing free", StringComparison.Ordinal), limited);

		// 5. A rate limit's pause is kept to as well.
		Fresh();
		var quiet = Ready("fgquiet", GamerFarm.Modules.FreeClaims.Games);
		DateTime back = DateTime.UtcNow.AddMinutes(40);
		fgT.GetField("_quietUntil", AnyInst)!.SetValue(quiet, back);
		string paused = await Commands.RunAsync(mgr, "freegames fgquiet");
		Check("freegames: while Steam has asked it to slow down it asks nothing, and says until when",
			(claims.Count == 0) && paused.Contains($"fgquiet: Steam asked it to slow down - it tries again after {Fmt.Clock(back)}", StringComparison.Ordinal), paused);

		// 6. Paused, like the loop: it waits.
		Fresh();
		Ready("fgpaused", GamerFarm.Modules.FreeClaims.Games);
		typeof(GamerFarm.Core.Bot).GetProperty("Paused", AnyInst)!.SetValue(bots["fgpaused"], true);
		search = Search(3999001);
		string waited = await Commands.RunAsync(mgr, "freegames fgpaused");
		Check("freegames: a paused account isn't touched - it says why", (claims.Count == 0) && waited.Contains("fgpaused: not now - it's paused", StringComparison.Ordinal), waited);

		// 7. Human mode: one typed while the loop's look is still going waits its turn - and that look claims two and spaces the
		// next 20-120 minutes. The command had already asked the gate, so it claimed two more straight after.
		Fresh();
		var spaced = Ready("fgspaced", GamerFarm.Modules.FreeClaims.Games);
		bots["fgspaced"].Cfg.LegitMode = true;
		bots["fgspaced"].Cfg.WakeDelayMinMinutes = 0;
		bots["fgspaced"].Cfg.WakeDelayMaxMinutes = 0;
		search = Search(3999001);
		var spacedLooking = (SemaphoreSlim) lookingF.GetValue(spaced)!;
		await spacedLooking.WaitAsync();
		Task<string> queued;

		try {
			queued = Commands.RunAsync(mgr, "freegames fgspaced");
			await Task.Delay(300);   // past its look at the gate, waiting for the loop's look
			((GamerFarm.Modules.HumanGate) fgT.GetProperty("Gate", AnyInst)!.GetValue(spaced)!).Space(20, 120);
		} finally {
			spacedLooking.Release();
		}

		string afterSpacing = await queued;
		Check("freegames: in human mode, one that waited behind a look keeps to the spacing that look started - nothing claimed, and it says why",
			(claims.Count == 0) && afterSpacing.Contains("fgspaced: not now - it did something at ", StringComparison.Ordinal)
			&& afterSpacing.Contains("human mode spaces things out", StringComparison.Ordinal), afterSpacing);

		// 8. The account's web sign-in drops while a claim is out: said as the sign-out it is, not "Steam didn't answer in time".
		Fresh();
		Ready("fgweb", GamerFarm.Modules.FreeClaims.Games);
		search = Search(3999001);
		dropWebOf = "fgweb";
		string webDropped = await Commands.RunAsync(mgr, "freegames fgweb");
		dropWebOf = "";
		Check("freegames: the web sign-in dropping partway is said plainly, as signed out",
			webDropped.Contains("fgweb: the look for free games stopped - fgweb signed out before it was done; 'freegames' looks again once it's signed in", StringComparison.Ordinal)
			&& !webDropped.Contains("didn't answer in time", StringComparison.Ordinal), webDropped);

		// 9. After a restart the store's answers are gone: what didn't work last time is said by the name kept with it, not
		// "p/5999005" - and one kept by the version before, with no name, in plain words.
		Fresh();
		var named = Ready("fgnames", GamerFarm.Modules.FreeClaims.Games);
		search = Search();
		store["3999005|basic"] = """{"3999005":{"success":true,"data":{"type":"game","name":"Fake Retry Game","is_free":false,"price_overview":{"discount_percent":100}}}}""";
		noAnswer.Add("fgnames");
		lock (picsFound) {
			picsFound[5999005u] = Candidate(5999005, 3999005);
		}

		string firstTry = await Commands.RunAsync(mgr, "freegames fgnames");
		lock (verdicts) {
			verdicts.Clear();
		}
		((System.Collections.Concurrent.ConcurrentDictionary<uint, string>) typeof(GamerFarm.Core.GameNames).GetField("Known", AnyStatic)!.GetValue(null)!).TryRemove(3999005u, out _);
		((IDictionary) failedF.GetValue(named)!).Clear();
		var onDisk = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(StateOf("fgnames")))!;
		onDisk["Failed"]!["p/5999006"] = new System.Text.Json.Nodes.JsonObject { ["Tries"] = 1, ["NotBeforeTicks"] = DateTime.UtcNow.AddHours(2).Ticks };
		File.WriteAllText(StateOf("fgnames"), onDisk.ToJsonString());
		fgT.GetMethod("Load", AnyInst)!.Invoke(named, null);
		lock (picsFound) {
			picsFound[5999006u] = Candidate(5999006, 3999006);
		}

		string afterRestart = await Commands.RunAsync(mgr, "freegames fgnames");
		lock (picsFound) {
			picsFound.Remove(5999005u);
			picsFound.Remove(5999006u);
		}
		noAnswer.Clear();
		Check("freegames after a restart: what didn't work last time is said by its name, kept with it",
			afterRestart.Contains("  Fake Retry Game - it didn't work last time - it tries again after ", StringComparison.Ordinal) && !afterRestart.Contains("p/", StringComparison.Ordinal),
			firstTry + " || " + afterRestart);
		Check("freegames after a restart: ...and one kept by the version before, with no name, as a package in plain words",
			afterRestart.Contains("  package 5999006 - it didn't work last time - it tries again after ", StringComparison.Ordinal), afterRestart);

		// 10. Signed in again quickly while a look is still going: the loop starting over doesn't read the saved state in over
		// the one that look is using - only once it's done.
		Fresh();
		var reloaded = Ready("fgreload", GamerFarm.Modules.FreeClaims.Off);
		File.WriteAllText(StateOf("fgreload"), $$$"""{"Seen":[],"Failed":{"g/3999001":{"Tries":1,"NotBeforeTicks":{{{DateTime.UtcNow.AddHours(2).Ticks}}}}},"QuietUntilTicks":0}""");
		DateTime inUse = DateTime.UtcNow.AddMinutes(40);
		quietF.SetValue(reloaded, inUse);
		var reloadLooking = (SemaphoreSlim) lookingF.GetValue(reloaded)!;
		await reloadLooking.WaitAsync();
		bool untouched;

		try {
			await reloaded.StartAsync();
			await Task.Delay(300);
			untouched = ((DateTime) quietF.GetValue(reloaded)! == inUse) && (((IDictionary) failedF.GetValue(reloaded)!).Count == 0);
		} finally {
			reloadLooking.Release();
		}

		bool loadedAfter = false;
		for (int i = 0; (i < 100) && !loadedAfter; i++) {
			await Task.Delay(20);
			loadedAfter = ((IDictionary) failedF.GetValue(reloaded)!).Count == 1;
		}
		await reloaded.StopAsync();
		Check("freegames: starting over while a look is going leaves its state alone, and reads the saved one in once it's done", untouched && loadedAfter, $"{untouched} {loadedAfter}");

		Check("freegames: listed with the free commands, and a bare one from Steam chat means that account",
			(Commands.Resolve("freegames")?.Group == Commands.GroupFree) && Commands.DefaultsToThisBot("freegames") && !Commands.SteamChatRefuses("freegames")
			&& (Commands.ThisBotFilledIn(mgr, "freegames", "fgclaim") == "freegames fgclaim"));
	} finally {
		fetchP.SetValue(null, fetchBefore);
		claimP.SetValue(null, claimBefore);
		pausesP.SetValue(null, false);
		Fresh();

		foreach (GamerFarm.Core.Bot b in made) {
			await b.DisposeAsync();
		}

		GamerFarm.Config.ConfigStore.UseRoot(realRoot);

		TestTemp.Gone(tmpRoot);   // tried again while a late write lets go (slow Macs)
	}
}

// ── update file: a gamer.farm zip on this PC, installed the way an update is - only from this PC ──────────────────────
internal static async Task Block165Async() {
	const BindingFlags AnyStatic = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
	Type su = typeof(GamerFarm.Core.SelfUpdate);
	string realRoot = GamerFarm.Config.ConfigStore.Root;
	string tmpRoot = Path.Combine(Path.GetTempPath(), "nf-update-file-" + Guid.NewGuid().ToString("N"));
	string zips = Path.Combine(tmpRoot, "dev builds (1)");
	Directory.CreateDirectory(Path.Combine(tmpRoot, "config", "state"));
	Directory.CreateDirectory(zips);
	GamerFarm.Config.ConfigStore.UseRoot(tmpRoot);
	string exe = FakeProgram.ExeFor(FakeProgram.Here);

	// A zip the way the release script makes one (see FakeProgram): for this machine, or the kind of computer named.
	string Zip(string name, Version version, bool withExe = true, string? rid = null)
		=> FakeProgram.Zip(Path.Combine(zips, name), version, rid, withExe: withExe, extra: [("README.md", "readme")]);
	string Mine(string v) => OperatingSystem.IsWindows() ? $"gamer.farm-v{v}-portable.zip" : $"gamer.farm-v{v}_{GamerFarm.Core.Platform.ReleaseRid}.zip";
	string newer = Zip(Mine("9.9.9"), new Version(9, 9, 9));
	string older = Zip(Mine("1.6.0"), new Version(1, 6, 0));
	string same = Zip(Mine(Build.Version), Version.Parse(Build.Version));
	// For another kind of computer, really: a Mac's off Windows (told by its name there), Windows' own off it (gamerFarm.exe).
	string other = OperatingSystem.IsWindows() ? Zip("gamer.farm-v9.9.9_osx-arm64.zip", new Version(9, 9, 9), rid: "osx-arm64")
		: Zip("gamer.farm-v9.9.9-portable.zip", new Version(9, 9, 9), rid: "win-x64");
	// ...and off Windows the other chip, by what's in it - under this machine's own name. Apple silicon runs an Intel Mac's
	// program, so there it's Intel that has no other.
	string? otherChipRid = FakeProgram.Here switch {
		"linux-x64" => "linux-arm64", "linux-arm64" => "linux-x64", "osx-x64" => "osx-arm64", _ => null
	};
	string? otherChip = otherChipRid == null ? null : Zip(Mine("9.9.7"), new Version(9, 9, 7), rid: otherChipRid);
	string noExe = Zip(Mine("9.9.8"), new Version(9, 9, 8), withExe: false);
	MethodInfo look = su.GetMethod("LookInZip", AnyStatic)!;
	(string? V, GamerFarm.Core.Said Why) Look(string path) {
		var (v, why) = ((string?, GamerFarm.Core.Said)) look.Invoke(null, [path])!;
		return (v, why);
	}

	var mgr = new GamerFarm.Core.BotManager(new GamerFarm.Config.GlobalConfig { WebEnabled = false });
	GamerFarm.Core.BotManager? hostBefore = Commands.Host;
	PropertyInfo startP = su.GetProperty("StartSwap", AnyStatic)!, exitP = su.GetProperty("ExitForSwap", AnyStatic)!;
	object? startBefore = startP.GetValue(null), exitBefore = exitP.GetValue(null);
	Func<IEnumerable<GamerFarm.Core.Bot>>? fleetBefore = GamerFarm.Core.SelfUpdate.Fleet;

	try {
		string renamed = Path.Combine(zips, Mine("1.2.3"));
		File.Copy(newer, renamed);
		Check("update file: reads the version from the program in the zip, not the file name",
			(Look(newer).V == "9.9.9") && (Look(renamed).V == "9.9.9"), Look(renamed).Why.ToString());
		// 2.0.0: the release zips are gamer.farm-*, with the same files again as nocat.farm-* for copies before the rename.
		string oldName = Path.Combine(zips, Mine("9.9.9").Replace("gamer.farm-", "nocat.farm-", StringComparison.Ordinal));
		File.Copy(newer, oldName);
		Check("update file (2.0.0): a zip under the name before the rename (nocat.farm-v...) goes in like one named gamer.farm",
			Look(oldName).V == "9.9.9", Look(oldName).Why.ToString());
		using (System.Text.Json.JsonDocument both = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new {
			assets = new[] { "gamer.farm-v2.0.0-portable.zip", "gamer.farm-v2.0.0-setup.exe", "gamer.farm-v2.0.0_linux-arm.zip", "gamer.farm-v2.0.0_linux-arm64.zip",
				"gamer.farm-v2.0.0_linux-x64.zip", "gamer.farm-v2.0.0_osx-arm64.zip", "gamer.farm-v2.0.0_osx-x64.zip", "nocat.farm-v2.0.0-portable.zip",
				"nocat.farm-v2.0.0_linux-arm.zip", "nocat.farm-v2.0.0_linux-arm64.zip", "nocat.farm-v2.0.0_linux-x64.zip", "nocat.farm-v2.0.0_osx-arm64.zip",
				"nocat.farm-v2.0.0_osx-x64.zip", "nocatfarm.rep4rep.dll" }
				.Select(static n => new { name = n, browser_download_url = "https://github.com/VisaHolder/gamerfarm/releases/download/v2.0.0/" + n, size = 1 }).ToArray()
		}))) {
			string? picked = GamerFarm.Core.SelfUpdate.ZipForThisMachine(both.RootElement)?.Url;
			Check("update (2.0.0): a release with every zip under both names - this machine's gamer.farm zip is the one installed",
				picked == "https://github.com/VisaHolder/gamerfarm/releases/download/v2.0.0/" + Mine("2.0.0"), picked ?? "none");
		}
		using (System.Text.Json.JsonDocument onlyOld = System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(new {
			assets = new[] { "nocat.farm-v1.9.3-portable.zip", "nocat.farm-v1.9.3-setup.exe", "nocat.farm-v1.9.3_linux-arm.zip", "nocat.farm-v1.9.3_linux-arm64.zip",
				"nocat.farm-v1.9.3_linux-x64.zip", "nocat.farm-v1.9.3_osx-arm64.zip", "nocat.farm-v1.9.3_osx-x64.zip" }
				.Select(static n => new { name = n, browser_download_url = "https://github.com/VisaHolder/nocatfarm/releases/download/v1.9.3/" + n, size = 1 }).ToArray()
		}))) {
			string? picked = GamerFarm.Core.SelfUpdate.ZipForThisMachine(onlyOld.RootElement)?.Url;
			Check("update (2.0.0): a release from before the rename (only nocat.farm-* zips) still has this machine's zip - going back to one works",
				picked == "https://github.com/VisaHolder/nocatfarm/releases/download/v1.9.3/" + Mine("1.9.3").Replace("gamer.farm-", "nocat.farm-", StringComparison.Ordinal), picked ?? "none");
		}
		Check("update file: no file there - says so", (Look(Path.Combine(zips, "gone.zip")).V == null)
			&& Look(Path.Combine(zips, "gone.zip")).Why.ToString().Contains("there's no file at", StringComparison.Ordinal));
		Check("update file: a zip for another kind of computer is refused, and says which one this needs",
			(Look(other).V == null) && Look(other).Why.ToString().Contains("another kind of computer", StringComparison.Ordinal)
			&& ((otherChip == null) || ((Look(otherChip).V == null) && Look(otherChip).Why.ToString().Contains("another kind of computer", StringComparison.Ordinal))),
			$"{Look(other).Why} | {(otherChip == null ? "" : Look(otherChip).Why.ToString())}");
		Check("update file: a zip without the program in it is refused, like a download would be",
			(Look(noExe).V == null) && Look(noExe).Why.ToString().Contains($"there's no {exe} in it", StringComparison.Ordinal), Look(noExe).Why.ToString());

		// Only at this PC: Telegram, Discord and plugins run commands without it, Steam chat too, and a dashboard request
		// counts only when it really came from this PC.
		string fromChat = await Commands.RunAsync(mgr, $"update file {newer}");
		Commands.Host = mgr;
		string fromSteam = await Commands.RunAsync($"update file {newer}", "someaccount");
		Check("update file: refused from Telegram, Discord (and plugins), and from Steam chat - and says where it works",
			fromChat.Contains("only works at this PC", StringComparison.Ordinal) && fromSteam.Contains("only works at this PC", StringComparison.Ordinal), fromChat + " / " + fromSteam);
		Microsoft.AspNetCore.Http.DefaultHttpContext From(string ip, string? forwarded = null) {
			var ctx = new Microsoft.AspNetCore.Http.DefaultHttpContext();
			ctx.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(ip);
			if (forwarded != null) {
				ctx.Request.Headers["X-Forwarded-For"] = forwarded;
			}
			return ctx;
		}
		MethodInfo atThisPc = typeof(GamerFarm.Web.WebHost).GetMethod("AtThisPc", AnyStatic)!;
		bool At(Microsoft.AspNetCore.Http.HttpContext c) => (bool) atThisPc.Invoke(null, [c])!;
		string web = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", "Web", "WebHost.cs")).Replace("\r\n", "\n");
		Check("update file: the dashboard counts as this PC only from this PC - not a phone, the internet, or the internet through a proxy here",
			At(From("127.0.0.1")) && At(From("::1")) && !At(From("192.168.1.20")) && !At(From("203.0.113.9")) && !At(From("127.0.0.1", "203.0.113.9"))
			&& web.Contains("string output = AtThisPc(ctx)\n\t\t\t\t? await Commands.RunAtThisPcAsync(_mgr, body.Line, \"dashboard on this PC\").ConfigureAwait(false)\n\t\t\t\t: MayInstallAddons(ctx)\n\t\t\t\t\t? await Commands.RunSignedInAsync(_mgr, body.Line, \"dashboard from another device\").ConfigureAwait(false)\n\t\t\t\t\t: await Commands.RunLoggedAsync(_mgr, body.Line, \"dashboard from another device\").ConfigureAwait(false);", StringComparison.Ordinal)
			// 1.9.0: signed in with the password, the Console may install add-ons - but it's still not this PC ('update file')
			&& File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", "Commands.cs")).Contains("await RunAsync(mgr, input, atThisPc: false, addons: true)", StringComparison.Ordinal));

		if (GamerFarm.Core.SelfUpdate.Supported) {
			string old = await Commands.RunAtThisPcAsync(mgr, $"update file {older}");
			string sameSaid = await Commands.RunAtThisPcAsync(mgr, $"update file {same}");
			Check("update file: an older version needs force, and says so plainly",
				old.Contains($"has gamer.farm 1.6.0, and you have {Build.Version} - an older one", StringComparison.Ordinal) && old.Contains($"update file {older} force", StringComparison.Ordinal)
				&& !GamerFarm.Core.SelfUpdate.Busy, old);
			Check("update file: so does the same version", sameSaid.Contains("the same version", StringComparison.Ordinal) && sameSaid.Contains(" force", StringComparison.Ordinal), sameSaid);

			// Older than the first version that tells the swap script it came up: put in, every account signed out, it never said
			// "ok", and three minutes later it was put back as "didn't start". Refused before anything happens, force or not.
			string ancient = Zip(Mine("1.4.5"), new Version(1, 4, 5));
			startP.SetValue(null, (Action<System.Diagnostics.ProcessStartInfo>) (_ => throw new InvalidOperationException("no swap in the checks")));
			exitP.SetValue(null, (Action) (() => { }));
			MethodInfo? tooOldFor = su.GetMethod("TooOld", AnyStatic, [typeof(string), typeof(bool)]);
			string? TooOld(string v, bool terminal) => tooOldFor == null ? "(none)" : ((GamerFarm.Core.Said?) tooOldFor.Invoke(null, [v, terminal]))?.ToEnglish();
			string oldest = su.GetProperty("OldestInstallable", AnyStatic)?.GetValue(null) as string ?? "(none)";
			string tooOld = await Commands.RunAtThisPcAsync(mgr, $"update file {ancient} force");
			string tooOldUnforced = await Commands.RunAtThisPcAsync(mgr, $"update file {ancient}");
			Check("update file: a version too old to say it started is refused, force or not, and says which is the oldest that can go in",
				tooOld.Contains($"1.4.5 is too old to install this way - the oldest that can is {oldest}", StringComparison.Ordinal) && (tooOldUnforced == tooOld)
				&& !GamerFarm.Core.SelfUpdate.Busy, $"{tooOld} | {tooOldUnforced}");
			bool signingOut = false;
			GamerFarm.Core.SelfUpdate.Fleet = () => {
				signingOut = true;
				return [];
			};
			string? refused = await GamerFarm.Core.SelfUpdate.ApplyAsync(CancellationToken.None, fromFile: ancient);
			Check("update file: ...and the install itself refuses it too - before an account signs out or the settings are saved",
				(refused?.Contains("1.4.5 is too old to install this way", StringComparison.Ordinal) == true) && !signingOut
				&& (!Directory.Exists(GamerFarm.Core.Rollback.Folder) || (Directory.GetFiles(GamerFarm.Core.Rollback.Folder, "before-1.4.5-*").Length == 0)), refused ?? "null");
			GamerFarm.Core.SelfUpdate.Fleet = fleetBefore;
			Check("update file: the oldest is 1.4.6, the first to say \"ok\" - and 1.5.4 on a Mac started from start.command, the first to find where in a new Terminal window",
				(TooOld("1.4.5", false)?.Contains("the oldest that can is 1.4.6", StringComparison.Ordinal) == true) && (TooOld("v1.4.6", false) == null)
				&& (TooOld("1.5.3", false) == null) && (TooOld("1.5.3", true)?.Contains("1.5.3 is too old to install this way - the oldest that can is 1.5.4", StringComparison.Ordinal) == true)
				&& (TooOld("1.5.4", true) == null), $"{TooOld("1.4.5", false)} | {TooOld("1.5.3", true)}");

			string wrong = await Commands.RunAtThisPcAsync(mgr, $"update file {other}");
			Check("update file: at this PC, the wrong platform's zip is still refused", wrong.Contains("another kind of computer", StringComparison.Ordinal) && !GamerFarm.Core.SelfUpdate.Busy, wrong);

			// A newer one goes the normal way: copied, unpacked, the safety copy, the countdown, the swap - which is only
			// looked at here, never started.
			System.Diagnostics.ProcessStartInfo? swapped = null;
			bool exited = false;
			startP.SetValue(null, (Action<System.Diagnostics.ProcessStartInfo>) (p => swapped = p));
			exitP.SetValue(null, (Action) (() => exited = true));
			GamerFarm.Core.SelfUpdate.Fleet = static () => [];
			string going = await Commands.RunAtThisPcAsync(mgr, $"update file {newer}");
			for (int i = 0; (i < 120) && !exited; i++) {
				await Task.Delay(500);
			}
			string note = Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "updated.txt");
			string staged = swapped?.Environment["NF_STAGED"] ?? "";
			Check("update file: a newer zip says what it installs, from which file",
				going.StartsWith($"installing gamer.farm 9.9.9 from {Path.GetFileName(newer)}", StringComparison.Ordinal), going);
			Check("update file: ...and goes down the normal swap: staged with the program, the note for \"updated A → B\", then gamer.farm closes",
				exited && (swapped != null) && File.Exists(Path.Combine(staged, exe)) && File.Exists(Path.Combine(staged, "gamerFarm.dll"))
				&& (swapped.Environment["NF_TAG"] == "file:9.9.9") && File.Exists(note) && File.ReadAllText(note).StartsWith($"{Build.Version}|9.9.9|", StringComparison.Ordinal),
				$"{exited} {swapped?.Environment["NF_TAG"]} {staged}");

			// Back as it was: nothing was started, so nothing owns the work folder.
			typeof(GamerFarm.Core.SelfUpdate).GetField("_busy", AnyStatic)!.SetValue(null, 0);
			typeof(GamerFarm.Core.SelfUpdate).GetField("_handedOver", AnyStatic)!.SetValue(null, false);
			if (swapped?.Environment["NF_WORK"] is { Length: > 0 } work) {
				try {
					Directory.Delete(work, true);
				} catch (IOException) {
				}
			}
			File.Delete(note);
			File.Delete(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-verify.txt"));
			File.Delete(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-notes.txt"));
		}

		// A version from a file that didn't start: put back, and not skipped - the release with that number is another build.
		GamerFarm.Core.UpdateCheck.Skipped = null;
		File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-failed.txt"), "crashed file:9.9.9");
		GamerFarm.Core.SelfUpdate.AnnounceIfJustUpdated();
		Check("update file: one that crashed is put back and said, but its version isn't skipped",
			(GamerFarm.Core.UpdateCheck.Skipped == null) && (GamerFarm.Core.SelfUpdate.LastFailure?.Contains("gamer.farm 9.9.9 from the file didn't start", StringComparison.Ordinal) == true),
			GamerFarm.Core.SelfUpdate.LastFailure ?? "null");

		// The same version from a file ('force'), whose files didn't all copy in: the note names the version that's running, and
		// that was read as done - "updated 1.7.3 → 1.7.3" and "Install complete" - before the copy's failure was looked at.
		long sameMark = Log.Recent(1).LastOrDefault()?.Seq ?? 0;
		string sameNote = Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "updated.txt");
		File.WriteAllText(sameNote, $"{Build.Version}|{Build.Version}|12|3|{DateTime.UtcNow.Ticks}");
		File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-failed.txt"), "8");
		GamerFarm.Core.SelfUpdate.AnnounceIfJustUpdated();
		bool saidUpdated = Log.Since(sameMark).Any(static e => e.Said.ToEnglish().Contains($"updated {Build.Version} → {Build.Version}", StringComparison.Ordinal));
		Check("update file, the same version: files that didn't copy in are said as the failure - never \"updated A → A\" first",
			!saidUpdated && (GamerFarm.Core.SelfUpdate.LastFailure?.StartsWith("update failed:", StringComparison.Ordinal) == true) && !File.Exists(sameNote),
			$"{saidUpdated} | {GamerFarm.Core.SelfUpdate.LastFailure}");
	} finally {
		startP.SetValue(null, startBefore);
		exitP.SetValue(null, exitBefore);
		GamerFarm.Core.SelfUpdate.Fleet = fleetBefore;
		Commands.Host = hostBefore;
		GamerFarm.Core.UpdateCheck.Skipped = null;
		GamerFarm.Config.ConfigStore.UseRoot(realRoot);

		TestTemp.Gone(tmpRoot);   // tried again while a late write lets go (slow Macs)
	}
}

// ── update file: whose program it is, for every kind of computer - whichever one these checks run on ────────────────────
// A Mac's checks can't run here, so its side is checked from every machine: the program's start for each kind of computer
// put to SelfUpdate.RunsOn as each one, and the whole zip to LookInZipFor.
internal static void Block166() {
	MethodInfo runsOnM = typeof(GamerFarm.Core.SelfUpdate).GetMethod("RunsOn", BindingFlags.NonPublic | BindingFlags.Static)!;
	RunsOnCheck runsOn = runsOnM.CreateDelegate<RunsOnCheck>();
	string[] rids = ["linux-x64", "linux-arm64", "osx-x64", "osx-arm64"];
	byte[] MachOBigEndian(uint cpu) {
		byte[] b = new byte[32];
		System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b, 0xFEEDFACF);
		System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(4), cpu);
		return b;
	}

	// What each program is, and the machines that run it: Apple silicon runs an Intel Mac's program too (Rosetta).
	(string What, byte[] Program, string[] RunsOn)[] programs = [
		("Linux x64 (ELF 62)", FakeProgram.For("linux-x64"), ["linux-x64"]),
		("Linux arm64 (ELF 183)", FakeProgram.For("linux-arm64"), ["linux-arm64"]),
		("Intel Mac (Mach-O 0x01000007)", FakeProgram.For("osx-x64"), ["osx-x64", "osx-arm64"]),
		("Apple silicon (Mach-O 0x0100000C)", FakeProgram.For("osx-arm64"), ["osx-arm64"]),
		("Apple silicon, big-endian Mach-O", MachOBigEndian(FakeProgram.AppleSilicon), ["osx-arm64"]),
		("universal, both", FakeProgram.Fat(false, FakeProgram.Intel, FakeProgram.AppleSilicon), ["osx-x64", "osx-arm64"]),
		("universal 64-bit list, Apple silicon only", FakeProgram.Fat(true, FakeProgram.AppleSilicon), ["osx-arm64"]),
	];
	List<string> wrong = [];
	foreach ((string what, byte[] program, string[] runsOnThese) in programs) {
		foreach (string rid in rids) {
			bool? said = runsOn(program, rid, $"gamer.farm-v1.7.4_{rid}.zip");
			if (said != runsOnThese.Contains(rid)) {
				wrong.Add($"{what} on {rid}: {said?.ToString() ?? "not a program"}");
			}
		}
	}
	foreach ((string what, byte[] program) in new[] { ("Windows' MZ", FakeProgram.For("win-x64")), ("nothing", Array.Empty<byte>()), ("text", "program"u8.ToArray()) }) {
		foreach (string rid in rids) {
			if (runsOn(program, rid, $"gamer.farm-v1.7.4_{rid}.zip") != null) {
				wrong.Add($"{what} on {rid}: taken for a Linux or Mac program");
			}
		}
	}
	Check("update file: whose program it is - ELF and Mach-O (plain, big-endian, universal) put to every Linux and Mac machine", wrong.Count == 0, string.Join(" | ", wrong));

	// The whole zip, as 'update file' reads it on each kind of computer: the pretend one for that machine is taken, version
	// read from its gamerFarm.dll - the same way on all of them.
	string zips = Path.Combine(Path.GetTempPath(), "nf-rids-" + Guid.NewGuid().ToString("N"));
	Directory.CreateDirectory(zips);
	try {
		List<string> refused = [];
		foreach (string rid in rids.Append("win-x64")) {
			string name = rid.StartsWith("win-", StringComparison.Ordinal) ? "gamer.farm-v1.7.4-portable.zip" : $"gamer.farm-v1.7.4_{rid}.zip";
			string path = FakeProgram.Zip(Path.Combine(zips, name), new Version(1, 7, 4), rid);
			var (v, why) = ((string?, GamerFarm.Core.Said)) typeof(GamerFarm.Core.SelfUpdate).GetMethod("LookInZipFor", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [path, rid])!;
			if (v != "1.7.4") {
				refused.Add($"{rid}: {why.ToEnglish()}");
			}
		}
		Check("update file: the pretend gamer.farm for each kind of computer is taken there, its version read from gamerFarm.dll", refused.Count == 0, string.Join(" | ", refused));
	} finally {
		TestTemp.Gone(zips);   // tried again while a late write lets go (slow Macs)
	}
}

// ── update file with no path, update versions, update to: a window to pick the zip, and going back on a pretend GitHub ──
internal static async Task Block167Async() {
	const BindingFlags AnyStatic = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
	Type su = typeof(GamerFarm.Core.SelfUpdate);
	Type uc = typeof(GamerFarm.Core.UpdateCheck);
	string realRoot = GamerFarm.Config.ConfigStore.Root;
	string tmpRoot = Path.Combine(Path.GetTempPath(), "nf-update-to-" + Guid.NewGuid().ToString("N"));
	string zips = Path.Combine(tmpRoot, "zips");
	Directory.CreateDirectory(Path.Combine(tmpRoot, "config", "state"));
	Directory.CreateDirectory(zips);
	GamerFarm.Config.ConfigStore.UseRoot(tmpRoot);
	string exe = FakeProgram.ExeFor(FakeProgram.Here);
	string cur = Build.Version;

	// A release zip as the release script makes one, for this machine (see FakeProgram).
	byte[] ZipBytes(Version version) => FakeProgram.ZipBytes(version);
	string Mine(string v) => OperatingSystem.IsWindows() ? $"gamer.farm-v{v}-portable.zip" : $"gamer.farm-v{v}_{GamerFarm.Core.Platform.ReleaseRid}.zip";
	string notMine = OperatingSystem.IsWindows() ? "gamer.farm-v1.6.3_osx-arm64.zip" : "gamer.farm-v1.6.3-portable.zip";
	string olderZip = Path.Combine(zips, Mine("1.6.0"));
	File.WriteAllBytes(olderZip, ZipBytes(new Version(1, 6, 0)));

	// A pretend GitHub on this PC: the newest release, the list of them, one by its tag, and the zips - by path, like the real one.
	System.Net.Sockets.TcpListener listener = new(System.Net.IPAddress.Loopback, 0);
	listener.Start();
	int port = ((System.Net.IPEndPoint) listener.LocalEndpoint).Port;
	Dictionary<string, byte[]> served = new(StringComparer.Ordinal);
	List<string> askedFor = [];
	CancellationTokenSource stopServing = new();

	_ = Task.Run(async () => {
		while (!stopServing.IsCancellationRequested) {
			System.Net.Sockets.TcpClient client;

			try {
				client = await listener.AcceptTcpClientAsync(stopServing.Token);
			} catch {
				break;
			}

			using (client) {
				System.Net.Sockets.NetworkStream ns = client.GetStream();
				byte[] buffer = new byte[8192];
				string head = "";

				while (!head.Contains("\r\n\r\n", StringComparison.Ordinal)) {
					int read = await ns.ReadAsync(buffer);
					if (read <= 0) {
						break;
					}

					head += System.Text.Encoding.ASCII.GetString(buffer, 0, read);
				}

				string path = head.Split(' ').ElementAtOrDefault(1) ?? "";
				lock (askedFor) {
					askedFor.Add(path);
				}
				bool found = served.TryGetValue(path, out byte[]? body);
				body ??= System.Text.Encoding.UTF8.GetBytes("{\"message\":\"Not Found\"}");
				byte[] reply = System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 {(found ? "200 OK" : "404 Not Found")}\r\nContent-Type: application/octet-stream\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
				await ns.WriteAsync(reply);
				await ns.WriteAsync(body);
			}
		}
	});

	byte[] back = ZipBytes(new Version(1, 6, 1));
	served["/zips/" + Mine("1.6.1")] = back;
	object Release(string v, string[] assets, bool pre = false) => new {
		tag_name = "v" + v, html_url = "https://example.invalid/", body = "- a test", draft = false, prerelease = pre,
		assets = assets.Select(a => new { name = a, browser_download_url = $"http://127.0.0.1:{port}/zips/{a}", size = a == Mine("1.6.1") ? back.Length : 1234 }).ToArray()
	};
	byte[] Json(object o) => System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(o));
	served["/latest.json"] = Json(Release(cur, [Mine(cur)]));
	served["/releases"] = Json(new[] {
		Release("1.6.4", [Mine("1.6.4")], pre: true), Release(cur, [Mine(cur)]), Release("1.6.1", [Mine("1.6.1")]),
		Release("1.6.3", [notMine]), Release("1.6.2", [Mine("1.6.2")]), Release("1.4.5", [Mine("1.4.5")])
	});
	served["/releases/tags/v1.6.1"] = Json(Release("1.6.1", [notMine, Mine("1.6.1")]));

	var mgr = new GamerFarm.Core.BotManager(new GamerFarm.Config.GlobalConfig { WebEnabled = false });
	GamerFarm.Core.BotManager? hostBefore = Commands.Host;
	PropertyInfo startP = su.GetProperty("StartSwap", AnyStatic)!, exitP = su.GetProperty("ExitForSwap", AnyStatic)!;
	PropertyInfo pickerP = typeof(Commands).GetProperty("FilePicker", AnyStatic)!, pickingP = typeof(Commands).GetProperty("Picking", AnyStatic)!;
	object? startBefore = startP.GetValue(null), exitBefore = exitP.GetValue(null);
	Func<IEnumerable<GamerFarm.Core.Bot>>? fleetBefore = GamerFarm.Core.SelfUpdate.Fleet;
	GamerFarm.Config.GlobalConfig globalBefore = GamerFarm.Config.Live.Global;
	long Mark() => Log.Recent(1).LastOrDefault()?.Seq ?? 0;
	bool Said(long since, string english) => Log.Since(since).Any(e => e.Said.ToEnglish().Contains(english, StringComparison.Ordinal));

	Environment.SetEnvironmentVariable("GAMERFARM_UPDATE_FEED", $"http://127.0.0.1:{port}/latest.json");

	try {
		// ── update file with no path ──
		string remote = await Commands.RunAsync(mgr, "update file");
		Commands.Host = mgr;
		string fromSteam = await Commands.RunAsync("update file force", "someaccount");
		Check("update file with no path: refused away from this PC - Telegram, Discord, a phone, Steam chat - and no window opens",
			remote.Contains("only works at this PC", StringComparison.Ordinal) && fromSteam.Contains("only works at this PC", StringComparison.Ordinal) && (pickingP.GetValue(null) == null),
			remote + " / " + fromSteam);
		string web = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GamerFarm", "Web", "WebHost.cs")).Replace("\r\n", "\n");
		Check("update file: the dashboard's \"Install from a file\" shows only on this PC",
			web.Contains("CanPick = here && Commands.CanPickFile,", StringComparison.Ordinal) && web.Contains("bool here = AtThisPc(ctx);", StringComparison.Ordinal));

		if (GamerFarm.Core.SelfUpdate.Supported) {
			pickerP.SetValue(null, null);
			string noGui = await Commands.RunAtThisPcAsync(mgr, "update file");
			Check("update file with no path: with no desktop to pick on (Linux, Mac, Docker, --no-gui) it says to type the path",
				noGui.Contains("update file <path to the zip>", StringComparison.Ordinal) && !Commands.CanPickFile && (pickingP.GetValue(null) == null), noGui);

			int opened = 0;
			pickerP.SetValue(null, (Func<Task<string?>>) (() => {
				Interlocked.Increment(ref opened);

				return Task.FromResult<string?>(null);
			}));
			long before = Mark();
			string pick = await Commands.RunAtThisPcAsync(mgr, "update file");
			await (Task) pickingP.GetValue(null)!;
			Check("update file with no path: a window to pick the file opens on this PC",
				(opened == 1) && pick.Contains("A window to pick the file opened on this PC", StringComparison.Ordinal) && Commands.CanPickFile, pick);
			Check("update file with no path: Cancel - nothing chosen, nothing changed", Said(before, "nothing chosen - nothing changed") && !GamerFarm.Core.SelfUpdate.Busy);

			pickerP.SetValue(null, (Func<Task<string?>>) (() => Task.FromResult<string?>(olderZip)));
			before = Mark();
			await Commands.RunAtThisPcAsync(mgr, "update file");
			await (Task) pickingP.GetValue(null)!;
			Check("update file with no path: the picked zip goes through the same checks as a typed one - an older one needs force",
				Said(before, $"has gamer.farm 1.6.0, and you have {cur} - an older one") && Said(before, $"update file {olderZip} force") && !GamerFarm.Core.SelfUpdate.Busy);
		}

		pickerP.SetValue(null, null);

		// ── update versions / update to ──
		_ = await GamerFarm.Core.UpdateCheck.LookAsync(force: true, quiet: true);
		string versions = await Commands.RunAsync(mgr, "update versions");
		Check("update versions: the older versions on GitHub with a zip for this computer, newest first - not this one, a test release, or one with no zip here",
			versions.Contains($"You have {cur}. You can go back to: 1.6.2, 1.6.1", StringComparison.Ordinal) && versions.Contains("update to 1.6.2", StringComparison.Ordinal)
			&& !versions.Contains("1.6.3", StringComparison.Ordinal) && !versions.Contains("1.6.4", StringComparison.Ordinal)
			&& (!GamerFarm.Core.SelfUpdate.Supported || !versions.Contains("1.4.5", StringComparison.Ordinal)), versions);
		Check("update versions: asks the same pretend GitHub the update check does", askedFor.Contains("/releases"), string.Join(" ", askedFor));

		string gone = await Commands.RunAsync(mgr, "update to 1.6.0");
		Check("update to: a version that's no longer on GitHub says so, and lists what is",
			gone.Contains("1.6.0 isn't on GitHub any more", StringComparison.Ordinal) && gone.Contains("You can go back to: 1.6.2, 1.6.1.", StringComparison.Ordinal) && !GamerFarm.Core.SelfUpdate.Busy, gone);

		if (GamerFarm.Core.SelfUpdate.Supported) {
			startP.SetValue(null, (Action<System.Diagnostics.ProcessStartInfo>) (_ => throw new InvalidOperationException("no swap in the checks")));
			exitP.SetValue(null, (Action) (() => { }));

			// On GitHub, but with no zip for this computer - yet: the Mac zips go up a while after the rest. "Isn't on GitHub any
			// more" sent somebody looking for a version that was right there.
			string noZip = await Commands.RunAsync(mgr, "update to 1.6.3");
			Check("update to: a version on GitHub with no download for this computer says so - not that it's gone",
				noZip.Contains("1.6.3 has no download for this computer (yet)", StringComparison.Ordinal) && !noZip.Contains("isn't on GitHub", StringComparison.Ordinal)
				&& !GamerFarm.Core.SelfUpdate.Busy, noZip);

			// Too old to say it started: refused straight away, before GitHub is even asked.
			int asked;
			lock (askedFor) {
				asked = askedFor.Count;
			}
			string ancient = await Commands.RunAsync(mgr, "update to 1.4.5");
			int askedAfter;
			lock (askedFor) {
				askedAfter = askedFor.Count;
			}
			Check("update to: a version too old to say it started is refused before anything is asked or downloaded",
				ancient.Contains("1.4.5 is too old to install this way - the oldest that can is ", StringComparison.Ordinal) && (askedAfter == asked) && !GamerFarm.Core.SelfUpdate.Busy, ancient);
		}

		string same = await Commands.RunAsync(mgr, "update to v" + cur);
		Check("update to: the version it's on already - nothing to do", same == $"You're on {cur} already.", same);
		string fromChat = await Commands.RunAsync("update to 1.6.1", "someaccount");
		Check("update to: never from Steam chat, as 'update accept' isn't", fromChat.Contains("has to be done at the PC", StringComparison.Ordinal) && !GamerFarm.Core.SelfUpdate.Busy, fromChat);

		if (GamerFarm.Core.SelfUpdate.Supported) {
			System.Diagnostics.ProcessStartInfo? swapped = null;
			bool exited = false;
			startP.SetValue(null, (Action<System.Diagnostics.ProcessStartInfo>) (p => swapped = p));
			exitP.SetValue(null, (Action) (() => exited = true));
			GamerFarm.Core.SelfUpdate.Fleet = static () => [];

			// Skipped once: asking for it by name is choosing it, as 'update accept' does. Typed from a phone: the same
			// rights as 'update accept' - signed in is enough.
			GamerFarm.Core.UpdateCheck.Skipped = "v1.6.1";
			string going = await Commands.RunAsync(mgr, "update to 1.6.1");
			for (int i = 0; (i < 120) && !exited; i++) {
				await Task.Delay(500);
			}

			string note = Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "updated.txt");
			string staged = swapped?.Environment["NF_STAGED"] ?? "";
			Check("update to: going back says what it keeps, and which version won't install by itself",
				going.StartsWith("Going back to 1.6.1: downloading it now", StringComparison.Ordinal)
				&& going.Contains("Your settings are saved first, and the ones 1.6.1 doesn't know come back when you update again.", StringComparison.Ordinal)
				&& going.Contains($"{cur} won't install by itself until a newer one is out; 'update accept' brings it back.", StringComparison.Ordinal), going);
			Check("update to: that release's own zip for this computer, down the normal swap - marked as going back",
				exited && (swapped != null) && File.Exists(Path.Combine(staged, exe)) && File.Exists(Path.Combine(staged, "gamerFarm.dll"))
				&& (swapped.Environment["NF_TAG"] == "back:1.6.1") && askedFor.Contains("/releases/tags/v1.6.1") && askedFor.Contains("/zips/" + Mine("1.6.1"))
				&& File.Exists(note) && File.ReadAllText(note).StartsWith($"{cur}|1.6.1|", StringComparison.Ordinal),
				$"{exited} {swapped?.Environment["NF_TAG"]} {staged}");
			string[] copies = Directory.Exists(GamerFarm.Core.Rollback.Folder) ? Directory.GetFiles(GamerFarm.Core.Rollback.Folder, $"before-1.6.1-from-{cur}-*.zip") : [];
			Check("update to: the whole config folder was saved first, as a backup takes it",
				(copies.Length == 1) && GamerFarm.Core.Backup.Inspect(File.ReadAllBytes(copies[0])).Ok, string.Join(" ", copies));
			Check("update to: the version gone back to isn't skipped", GamerFarm.Core.UpdateCheck.Skipped?.TrimStart('v') != "1.6.1", GamerFarm.Core.UpdateCheck.Skipped ?? "null");
			Check("update to: the version it came from is, as GitHub tags it - so the older version doesn't offer it",
				GamerFarm.Core.UpdateCheck.Skipped == "v" + cur, GamerFarm.Core.UpdateCheck.Skipped ?? "null");

			// Back as it was: nothing was started, so nothing owns the work folder.
			su.GetField("_busy", AnyStatic)!.SetValue(null, 0);
			su.GetField("_handedOver", AnyStatic)!.SetValue(null, false);
			if (swapped?.Environment["NF_WORK"] is { Length: > 0 } work) {
				try {
					Directory.Delete(work, true);
				} catch (IOException) {
				}
			}
			File.Delete(note);
			File.Delete(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-verify.txt"));
			File.Delete(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-notes.txt"));

			// As the older version sees it once it's up: the version it came from is out and newer, and it would install by
			// itself in the night. Skipped, it isn't reminded of or installed - and once it's not, it would be.
			uc.GetProperty("Available")!.SetValue(null, "v" + cur);
			GamerFarm.Config.Live.Global = new GamerFarm.Config.GlobalConfig {
				UpdateMode = GamerFarm.Core.UpdateModes.AtNight, AutoUpdateFromHour = 0, AutoUpdateUntilHour = 24, AutoUpdateWaitHours = 0
			};
			uc.GetField("_remindedAt", AnyStatic)!.SetValue(null, DateTime.MinValue);
			uc.GetField("_autoTriedAt", AnyStatic)!.SetValue(null, DateTime.MinValue);
			long quiet = Mark();
			GamerFarm.Core.UpdateCheck.RemindIfDue();
			GamerFarm.Core.UpdateCheck.AutoInstallIfDue(mgr);
			Check("update to: the newer version isn't offered again, or put back by itself at night",
				!Said(quiet, $"gamer.farm v{cur} is out") && !Said(quiet, $"installing v{cur} by itself") && !GamerFarm.Core.SelfUpdate.Busy);
			GamerFarm.Core.UpdateCheck.Skipped = null;
			long loud = Mark();
			GamerFarm.Core.UpdateCheck.RemindIfDue();
			Check("update to: ...which it would be, without the skip", Said(loud, $"reminder: gamer.farm v{cur} is out"));
			uc.GetProperty("Available")!.SetValue(null, null);

			// The older version didn't start and the newer one was put back: said as going back, and nothing is skipped for it.
			File.WriteAllText(Path.Combine(GamerFarm.Config.ConfigStore.ConfigDir, "state", "update-failed.txt"), "crashed back:1.6.1");
			GamerFarm.Core.SelfUpdate.AnnounceIfJustUpdated();
			Check("update to: an older version that didn't start - put back, said plainly, and not skipped",
				(GamerFarm.Core.UpdateCheck.Skipped == null) && (GamerFarm.Core.SelfUpdate.LastFailure?.Contains($"going back didn't work: gamer.farm 1.6.1 didn't start, so you're on {cur} again", StringComparison.Ordinal) == true),
				GamerFarm.Core.SelfUpdate.LastFailure ?? "null");
		}
	} finally {
		Environment.SetEnvironmentVariable("GAMERFARM_UPDATE_FEED", null);
		stopServing.Cancel();
		listener.Stop();
		pickerP.SetValue(null, null);
		startP.SetValue(null, startBefore);
		exitP.SetValue(null, exitBefore);
		GamerFarm.Core.SelfUpdate.Fleet = fleetBefore;
		GamerFarm.Config.Live.Global = globalBefore;
		Commands.Host = hostBefore;
		GamerFarm.Core.UpdateCheck.Skipped = null;
		uc.GetProperty("Available")!.SetValue(null, null);
		uc.GetProperty("Latest", AnyStatic)!.SetValue(null, null);
		uc.GetField("_releases", AnyStatic)!.SetValue(null, null);
		GamerFarm.Config.ConfigStore.UseRoot(realRoot);

		TestTemp.Gone(tmpRoot);   // tried again while a late write lets go (slow Macs)
	}
}
}
