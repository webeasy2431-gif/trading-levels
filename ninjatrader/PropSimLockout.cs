// PropSim Lockout for NinjaTrader 8 - a daily loss lock for your accounts.
//
// Unlike the PropSim indicators, this add-on DOES act on your orders. When an account's loss for the
// trading day reaches the limit, it:
//   1. closes that account's open positions and cancels its working orders (NinjaTrader's Flatten), and
//   2. for the next few hours, cancels any new order placed on that account the moment it appears.
// It never places an order that opens a position.
//
// The trading day starts at 6 PM New York. The day's loss is your closed trades (from the fills,
// minus commissions where NinjaTrader reports them) plus the open position (NinjaTrader's Unrealized
// P&L for the account). A loss on closed trades locks at once; one that includes the open position
// has to last 1.5 seconds first, so a single bad price tick can't trigger it.
//
// Settings: Documents\NinjaTrader 8\PropSimLockout\settings.txt (created the first time it runs).
// Stricter changes there apply at once. Looser ones (a higher limit, a shorter lock, fewer accounts)
// wait until the next 6 PM New York, so they can't be used to get out of a bad day.
// The lock is saved to state.txt in the same folder, so restarting NinjaTrader doesn't end it.
// log.txt records every lock, unlock and cancelled order; status.txt shows each account's day so far.
//
// Limits: it's a speed bump, not a wall. A market order can fill before the cancel reaches the
// exchange (it is then closed within about 3 seconds), it only sees trades made in NinjaTrader,
// and removing this file stops it. For a lock you can't undo, ask your prop firm for a daily loss limit.
//
// Install: put this file in Documents\NinjaTrader 8\bin\Custom\AddOns\ and press F5 in the
// NinjaScript Editor (or restart NinjaTrader). It starts by itself; there's nothing to add to a chart.

#region Using declarations
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using NinjaTrader.Cbi;
using NinjaTrader.NinjaScript;
#endregion

namespace NinjaTrader.NinjaScript.AddOns
{
	public class PropSimLockout : NinjaTrader.NinjaScript.AddOnBase
	{
		private static readonly object startGate = new object();
		private static PropSimLockoutEngine running;
		private PropSimLockoutEngine engine;

		protected override void OnStateChange()
		{
			if (State == State.SetDefaults)
			{
				Description = "PropSim Lockout: closes positions, cancels orders and blocks new orders on an account for a few hours once its loss for the day reaches your limit. Settings: Documents\\NinjaTrader 8\\PropSimLockout\\settings.txt";
				Name = "PropSim Lockout";
			}
			else if (State == State.Active)
			{
				PropSimLockoutEngine e;
				lock (startGate)
				{
					if (running != null)
						return;
					e = new PropSimLockoutEngine(Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "PropSimLockout"));
					e.Output = text =>
					{
						try { NinjaTrader.Code.Output.Process(text, PrintTo.OutputTab1); } catch { }
					};
					e.Message = ShowMessage;
					running = e;
					engine = e;
				}
				e.Start();
			}
			else if (State == State.Terminated)
			{
				PropSimLockoutEngine e = engine;
				if (e == null)
					return;
				engine = null;
				try { e.Stop(); } catch { }
				lock (startGate)
				{
					if (running == e)
						running = null;
				}
			}
		}

		private static void ShowMessage(string title, string text)
		{
			try
			{
				System.Windows.Application app = System.Windows.Application.Current;
				if (app == null)
					return;
				app.Dispatcher.InvokeAsync(() =>
				{
					try
					{
						System.Windows.Window owner = app.MainWindow;
						if (owner != null)
							System.Windows.MessageBox.Show(owner, text, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
						else
							System.Windows.MessageBox.Show(text, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
					}
					catch { }
				});
			}
			catch { }
		}
	}

	// All the lockout logic. It never holds its own lock while calling into NinjaTrader (reading an
	// account's lists, Get, Flatten, Cancel, the Output window, pop-ups), so it can't deadlock with
	// NinjaTrader's own threads.
	public sealed class PropSimLockoutEngine
	{
		public static Func<DateTime> UtcNow = () => DateTime.UtcNow;
		public static Func<DateTime> LocalNow = () => DateTime.Now;
		public static bool UseTimer = true;

		public Action<string> Output;
		public Action<string, string> Message;

		public const string Title = "PropSim Lockout";
		private const double BreachSeconds = 1.5;
		private const double ReflattenSeconds = 3;
		private const double RecancelSeconds = 2;
		private const double StartupSeconds = 60;
		private const double FreshSeconds = 120;
		private const double ResyncSeconds = 5;

		private readonly object gate = new object();
		private readonly object fileGate = new object();
		private readonly List<string> pendingLines = new List<string>();
		private readonly List<string[]> pendingMessages = new List<string[]>();
		private readonly string folder, settingsPath, statePath, logPath, statusPath;
		private readonly Dictionary<Account, Watch> watches = new Dictionary<Account, Watch>();
		private readonly Dictionary<string, AcctState> states = new Dictionary<string, AcctState>(StringComparer.OrdinalIgnoreCase);
		private TimeZoneInfo newYork;
		private Settings fileSettings = new Settings();
		private string settingsText;
		private string limitsDay = "";
		private double todayLimit, todayHours, todayRearm;
		private bool todayAll;
		private HashSet<string> todayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		private System.Threading.Timer timer;
		private int busy;
		private bool stopped;
		private DateTime lastSettingsCheck = DateTime.MinValue, lastAttach = DateTime.MinValue, lastStatus = DateTime.MinValue;

		public PropSimLockoutEngine(string folder)
		{
			this.folder = folder;
			settingsPath = Path.Combine(folder, "settings.txt");
			statePath = Path.Combine(folder, "state.txt");
			logPath = Path.Combine(folder, "log.txt");
			statusPath = Path.Combine(folder, "status.txt");
		}

		public string SettingsPath { get { return settingsPath; } }

		private sealed class Settings
		{
			public double Limit = 750, Hours = 4, Rearm = 375;
			public bool AllAccounts = true;
			public HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			public List<string> Problems = new List<string>();
		}

		private sealed class AcctState
		{
			public string Name;
			public string DayKey = "";
			public double DayClosed;
			public double PnlAtUnlock = double.NaN;
			public DateTime LockUntilUtc = DateTime.MinValue;
			public string LockDayKey = "";
			public int LocksToday;
		}

		private sealed class Pos
		{
			public int Qty;
			public double Avg;
		}

		private sealed class Watch
		{
			public Account Account;
			public string Name;
			public DateTime AttachedUtc;
			public readonly HashSet<string> Seen = new HashSet<string>();
			public readonly Dictionary<string, Pos> Tracked = new Dictionary<string, Pos>();
			public readonly Dictionary<Order, DateTime> CancelAsked = new Dictionary<Order, DateTime>();
			public DateTime LastExecUtc = DateTime.MinValue, BreachSinceUtc = DateTime.MinValue;
			public DateTime LastFlattenUtc = DateTime.MinValue, LastBlockedMsgUtc = DateTime.MinValue, LastReflattenLogUtc = DateTime.MinValue;
			public DateTime MismatchSinceUtc = DateTime.MinValue;
			public double Open, NtRealized = double.NaN;
		}

		private sealed class PosSnap
		{
			public Instrument Instrument;
			public string Key;
			public bool Long;
			public int Qty;
			public double Avg;
		}

		// ---------------------------------------------------------------- start / stop

		public void Start()
		{
			lock (gate)
			{
				newYork = FindNewYork();
				try { Directory.CreateDirectory(folder); } catch (Exception ex) { Log("Can't create the folder " + folder + ": " + ex.Message); }
				try
				{
					if (!File.Exists(settingsPath))
						File.WriteAllText(settingsPath, DefaultSettingsText());
				}
				catch (Exception ex) { Log("Can't write " + settingsPath + ": " + ex.Message); }
				ReadSettingsFile(true);
				ReadState();
				string day = DayKey(UtcNow());
				RollLimits(day);
				SaveState();
				Log(string.Format(CultureInfo.InvariantCulture, "Started. Trading day {0}: lock at a loss of {1}, for {2} hours; after a lock ends, lock again after another {3}. Protected accounts: {4}.",
					day, Money(todayLimit), Num(todayHours), Money(todayRearm), AccountsText()));
				foreach (AcctState st in states.Values)
					if (st.LockUntilUtc > UtcNow())
						Log(st.Name + " is still locked until " + NyText(st.LockUntilUtc) + " New York.");
			}
			try { Account.AccountStatusUpdate += OnAccountStatusUpdate; } catch (Exception ex) { Log("Can't watch for new accounts: " + ex.Message); }
			AttachAll();
			WriteStatus();
			Flush();
			if (UseTimer)
				timer = new System.Threading.Timer(_ => Tick(), null, 500, 500);
		}

		public void Stop()
		{
			List<Account> accounts;
			lock (gate)
			{
				if (stopped)
					return;
				stopped = true;
				accounts = new List<Account>(watches.Keys);
			}
			if (timer != null)
			{
				try { timer.Dispose(); } catch { }
				timer = null;
			}
			try { Account.AccountStatusUpdate -= OnAccountStatusUpdate; } catch { }
			foreach (Account a in accounts)
			{
				try
				{
					a.ExecutionUpdate -= OnExecutionUpdate;
					a.OrderUpdate -= OnOrderUpdate;
					a.PositionUpdate -= OnPositionUpdate;
					a.AccountItemUpdate -= OnAccountItemUpdate;
				}
				catch { }
			}
			lock (gate)
			{
				SaveState();
				Log("Stopped (NinjaTrader closing or the add-on recompiling). Locks are saved and resume when it starts again.");
			}
			Flush();
		}

		// Runs every half second (and from the tests).
		public void Tick()
		{
			if (Interlocked.Exchange(ref busy, 1) == 1)
				return;
			try
			{
				DateTime now;
				bool checkSettings, attach, status;
				lock (gate)
				{
					if (stopped)
						return;
					now = UtcNow();
					checkSettings = (now - lastSettingsCheck).TotalSeconds >= 3;
					if (checkSettings)
						lastSettingsCheck = now;
					attach = (now - lastAttach).TotalSeconds >= 5;
					if (attach)
						lastAttach = now;
					status = (now - lastStatus).TotalSeconds >= 30;
				}
				if (checkSettings)
					lock (gate)
						ReadSettingsFile(false);
				if (attach)
					AttachAll();
				foreach (Watch w in WatchList())
					Evaluate(w, null);
				if (status)
					WriteStatus();
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Error: " + ex.Message);
			}
			finally
			{
				Flush();
				Interlocked.Exchange(ref busy, 0);
			}
		}

		private List<Watch> WatchList()
		{
			lock (gate)
				return new List<Watch>(watches.Values);
		}

		// ---------------------------------------------------------------- accounts

		private void AttachAll()
		{
			List<Account> all = new List<Account>();
			try
			{
				lock (Account.All)
					foreach (Account a in Account.All)
						if (a != null)
							all.Add(a);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Can't list accounts: " + ex.Message);
				return;
			}
			foreach (Account a in all)
			{
				lock (gate)
					if (stopped || watches.ContainsKey(a))
						continue;
				Attach(a);
			}
		}

		private void Attach(Account a)
		{
			List<string> seen = new List<string>();
			List<PosSnap> positions;
			try
			{
				lock (a.Executions)
					foreach (Execution x in a.Executions)
						if (x != null && !string.IsNullOrEmpty(x.ExecutionId))
							seen.Add(x.ExecutionId);
				positions = SnapPositions(a);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Can't read account " + a.Name + ": " + ex.Message);
				return;
			}
			Watch w;
			lock (gate)
			{
				if (stopped || watches.ContainsKey(a))
					return;
				w = new Watch { Account = a, Name = a.Name ?? "", AttachedUtc = UtcNow() };
				foreach (string id in seen)
					w.Seen.Add(id);
				foreach (PosSnap p in positions)
					w.Tracked[p.Key] = new Pos { Qty = p.Long ? p.Qty : -p.Qty, Avg = p.Avg };
				watches[a] = w;
				AcctState st = GetState(w.Name);
				RollDay(st, DayKey(UtcNow()));
				Log(string.Format("Found account {0}: {1}.", w.Name, Protected(w.Name) ? "protected" : "not protected (only tracked)"));
			}
			try
			{
				a.ExecutionUpdate += OnExecutionUpdate;
				a.OrderUpdate += OnOrderUpdate;
				a.PositionUpdate += OnPositionUpdate;
				a.AccountItemUpdate += OnAccountItemUpdate;
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Can't watch account " + w.Name + ": " + ex.Message);
			}
		}

		private Watch Find(Account a)
		{
			Watch w;
			if (a != null && watches.TryGetValue(a, out w))
				return w;
			return null;
		}

		private AcctState GetState(string name)
		{
			AcctState st;
			if (!states.TryGetValue(name, out st))
			{
				st = new AcctState { Name = name };
				states[name] = st;
			}
			return st;
		}

		// Blank Accounts= protects every account except Sim101 and Playback. Accounts added by name during
		// the day are protected as well, even when the day started with everything (that's stricter).
		private bool Protected(string name)
		{
			if (todayNames.Contains(name))
				return true;
			return todayAll && !(string.Equals(name, "Sim101", StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith("Playback", StringComparison.OrdinalIgnoreCase)
				|| name.StartsWith("Backtest", StringComparison.OrdinalIgnoreCase));
		}

		private string AccountsText()
		{
			List<string> names = new List<string>(todayNames);
			names.Sort(StringComparer.OrdinalIgnoreCase);
			if (todayAll)
				return "every account except Sim101 and Playback" + (names.Count > 0 ? ", plus " + string.Join(", ", names.ToArray()) : "");
			if (names.Count == 0)
				return "none";
			return string.Join(", ", names.ToArray());
		}

		// ---------------------------------------------------------------- NinjaTrader events

		private void OnAccountStatusUpdate(object sender, AccountStatusEventArgs e)
		{
			try { AttachAll(); } catch { }
			Flush();
		}

		private void OnExecutionUpdate(object sender, ExecutionEventArgs e)
		{
			try
			{
				Execution x = e == null ? null : e.Execution;
				if (x == null)
					return;
				Account a = x.Account ?? sender as Account;
				Watch w;
				lock (gate)
				{
					if (stopped)
						return;
					w = Find(a);
					if (w == null)
						return;
					AddExecution(w, x);
				}
				Evaluate(w, null);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Error reading a fill: " + ex.Message);
			}
			Flush();
		}

		private void OnOrderUpdate(object sender, OrderEventArgs e)
		{
			try
			{
				Order o = e == null ? null : e.Order;
				Account a = (o == null ? null : o.Account) ?? sender as Account;
				Watch w;
				lock (gate)
					w = stopped ? null : Find(a);
				if (w != null)
					Evaluate(w, o);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Error checking an order: " + ex.Message);
			}
			Flush();
		}

		private void OnPositionUpdate(object sender, PositionEventArgs e)
		{
			try
			{
				Account a = (e == null || e.Position == null ? null : e.Position.Account) ?? sender as Account;
				Watch w;
				lock (gate)
					w = stopped ? null : Find(a);
				if (w != null)
					Evaluate(w, null);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Error checking a position: " + ex.Message);
			}
			Flush();
		}

		private void OnAccountItemUpdate(object sender, AccountItemEventArgs e)
		{
			try
			{
				if (e == null || (e.AccountItem != AccountItem.UnrealizedProfitLoss && e.AccountItem != AccountItem.RealizedProfitLoss))
					return;
				Account a = e.Account ?? sender as Account;
				Watch w;
				lock (gate)
					w = stopped ? null : Find(a);
				if (w != null)
					Evaluate(w, null);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Error reading P&L: " + ex.Message);
			}
			Flush();
		}

		// ---------------------------------------------------------------- fills -> closed P&L

		private void AddExecution(Watch w, Execution x)
		{
			string id = x.ExecutionId;
			if (!string.IsNullOrEmpty(id) && !w.Seen.Add(id))
				return;
			DateTime now = UtcNow();
			if ((now - w.AttachedUtc).TotalSeconds < StartupSeconds && Math.Abs((x.Time - LocalNow()).TotalSeconds) > FreshSeconds)
				return; // an earlier fill NinjaTrader is loading as it connects, already in the account's position
			if (x.Instrument == null || x.Instrument.MasterInstrument == null)
				return;
			double pointValue = x.Instrument.MasterInstrument.PointValue;
			int signed = x.MarketPosition == MarketPosition.Long ? x.Quantity : x.MarketPosition == MarketPosition.Short ? -x.Quantity : 0;
			if (signed == 0 || !(pointValue > 0) || double.IsNaN(x.Price))
			{
				Log(string.Format(CultureInfo.InvariantCulture, "{0}: couldn't use a fill ({1} {2} at {3}, point value {4}).", w.Name, x.MarketPosition, x.Quantity, x.Price, pointValue));
				return;
			}
			AcctState st = GetState(w.Name);
			RollDay(st, DayKey(now));
			string key = x.Instrument.FullName ?? "";
			Pos p;
			if (!w.Tracked.TryGetValue(key, out p))
			{
				p = new Pos();
				w.Tracked[key] = p;
			}
			double rate = x.Rate > 0 ? x.Rate : 1;
			double closed = Fill(p, signed, x.Price) * pointValue * rate;
			double commission = x.Commission > 0 ? x.Commission : 0;
			st.DayClosed += closed - commission;
			w.LastExecUtc = now;
			Log(string.Format(CultureInfo.InvariantCulture, "{0}: {1} {2} {3} at {4}. Closed P&L {5}{6}; day's closed P&L {7}.",
				w.Name, signed > 0 ? "bought" : "sold", Math.Abs(signed), key, x.Price, Money(closed),
				commission > 0 ? ", commission " + Money(commission) : "", Money(st.DayClosed)));
			SaveState();
		}

		// Applies a fill to an average-price position; returns the closed P&L in price points x quantity.
		private static double Fill(Pos p, int signed, double price)
		{
			if (p.Qty == 0 || Math.Sign(p.Qty) == Math.Sign(signed))
			{
				int total = p.Qty + signed;
				p.Avg = (p.Avg * Math.Abs(p.Qty) + price * Math.Abs(signed)) / Math.Abs(total);
				p.Qty = total;
				return 0;
			}
			int closing = Math.Min(Math.Abs(signed), Math.Abs(p.Qty));
			double result = (price - p.Avg) * closing * Math.Sign(p.Qty);
			int remaining = Math.Abs(signed) - closing;
			p.Qty += Math.Sign(signed) * closing;
			if (p.Qty == 0)
			{
				p.Avg = 0;
				if (remaining > 0)
				{
					p.Qty = Math.Sign(signed) * remaining;
					p.Avg = price;
				}
			}
			return result;
		}

		// ---------------------------------------------------------------- the decision

		private void Evaluate(Watch w, Order fromEvent)
		{
			Account a = w.Account;
			List<PosSnap> positions;
			List<Order> orders;
			double open, ntRealized;
			try
			{
				positions = SnapPositions(a);
				orders = SnapActiveOrders(a, fromEvent);
				open = a.Get(AccountItem.UnrealizedProfitLoss, Currency.UsDollar);
				ntRealized = a.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
			}
			catch (Exception ex)
			{
				lock (gate)
					Log("Can't read account " + w.Name + ": " + ex.Message);
				return;
			}
			List<Action> actions = new List<Action>();
			bool changed;
			lock (gate)
			{
				if (stopped)
					return;
				changed = Decide(w, positions, orders, open, ntRealized, actions);
			}
			foreach (Action act in actions)
			{
				try { act(); }
				catch (Exception ex)
				{
					lock (gate)
						Log(w.Name + ": NinjaTrader refused a close or cancel: " + ex.Message);
				}
			}
			if (changed)
				WriteStatus();
			Flush();
		}

		// Returns true when a lock started or ended.
		private bool Decide(Watch w, List<PosSnap> positions, List<Order> orders, double open, double ntRealized, List<Action> actions)
		{
			DateTime now = UtcNow();
			string day = DayKey(now);
			RollLimits(day);
			AcctState st = GetState(w.Name);
			RollDay(st, day);
			Resync(w, positions, now);
			w.Open = positions.Count == 0 || double.IsNaN(open) || double.IsInfinity(open) ? 0 : open;
			w.NtRealized = ntRealized;

			if (st.LockUntilUtc > now)
			{
				Sweep(w, st, positions, orders, actions, now);
				return false;
			}
			bool changed = false;
			if (st.LockUntilUtc != DateTime.MinValue)
			{
				st.PnlAtUnlock = st.LockDayKey == st.DayKey ? st.DayClosed + w.Open : double.NaN;
				st.LockUntilUtc = DateTime.MinValue;
				w.BreachSinceUtc = DateTime.MinValue;
				w.CancelAsked.Clear();
				SaveState();
				Log(string.Format("{0} is unlocked. {1}", w.Name, Protected(w.Name)
					? "It locks again at a day P&L of " + Money(Threshold(st)) + "."
					: "It isn't protected any more, so it won't lock again."));
				changed = true;
			}
			if (!Protected(w.Name))
			{
				w.BreachSinceUtc = DateTime.MinValue;
				return changed;
			}
			double threshold = Threshold(st);
			double total = st.DayClosed + w.Open;
			if (total <= threshold && positions.Count == 0)
			{
				Lock(w, st, total, threshold, positions, orders, actions, now);
				return true;
			}
			if (total <= threshold)
			{
				if (w.BreachSinceUtc == DateTime.MinValue)
					w.BreachSinceUtc = now;
				else if ((now - w.BreachSinceUtc).TotalSeconds >= BreachSeconds)
				{
					Lock(w, st, total, threshold, positions, orders, actions, now);
					return true;
				}
			}
			else
				w.BreachSinceUtc = DateTime.MinValue;
			return changed;
		}

		private double Threshold(AcctState st)
		{
			return double.IsNaN(st.PnlAtUnlock) ? -todayLimit : st.PnlAtUnlock - todayRearm;
		}

		private void Lock(Watch w, AcctState st, double total, double threshold, List<PosSnap> positions, List<Order> orders, List<Action> actions, DateTime now)
		{
			st.LockUntilUtc = now.AddHours(todayHours);
			st.LockDayKey = st.DayKey;
			st.LocksToday++;
			w.BreachSinceUtc = DateTime.MinValue;
			w.LastFlattenUtc = now;
			foreach (Order o in orders)
				w.CancelAsked[o] = now;
			SaveState();
			string why = double.IsNaN(st.PnlAtUnlock)
				? "today's loss reached the limit of " + Money(todayLimit)
				: "it lost another " + Money(todayRearm) + " after the last lock ended";
			string text = string.Format(CultureInfo.InvariantCulture,
				"{0} is locked: {1}.\n\nDay P&L {2} (closed trades {3}, open position {4}).\n\n{5}Trading on this account is locked until {6} New York ({7} hours). Any order placed on it before then is cancelled.",
				w.Name, why, Money(total), Money(st.DayClosed), Money(w.Open),
				positions.Count > 0 || orders.Count > 0 ? "Its positions are being closed and its orders cancelled.\n\n" : "",
				NyText(st.LockUntilUtc), Num(todayHours));
			Log(text.Replace("\n\n", " "));
			Popup(text);
			List<Instrument> instruments = Instruments(positions, orders);
			if (instruments.Count > 0)
			{
				Account a = w.Account;
				actions.Add(() => a.Flatten(instruments));
			}
		}

		// While locked: cancel every working order that isn't closing a position, and close any position.
		private void Sweep(Watch w, AcctState st, List<PosSnap> positions, List<Order> orders, List<Action> actions, DateTime now)
		{
			List<Order> cancel = new List<Order>();
			foreach (Order o in orders)
			{
				if (IsClosing(o, positions))
					continue;
				DateTime asked;
				if (w.CancelAsked.TryGetValue(o, out asked) && (now - asked).TotalSeconds < RecancelSeconds)
					continue;
				w.CancelAsked[o] = now;
				cancel.Add(o);
			}
			List<Order> gone = new List<Order>();
			foreach (Order o in w.CancelAsked.Keys)
				if (!orders.Contains(o))
					gone.Add(o);
			foreach (Order o in gone)
				w.CancelAsked.Remove(o);

			Account a = w.Account;
			if (cancel.Count > 0)
			{
				actions.Add(() => a.Cancel(cancel));
				List<string> names = new List<string>();
				foreach (Order o in cancel)
					names.Add(string.Format("{0} {1} {2} {3}", o.OrderAction, o.Quantity, o.Instrument == null ? "" : o.Instrument.FullName, o.OrderType));
				Log(w.Name + " is locked, so this order was cancelled: " + string.Join("; ", names.ToArray()) + ".");
				if ((now - w.LastBlockedMsgUtc).TotalSeconds >= 20)
				{
					w.LastBlockedMsgUtc = now;
					Popup(string.Format("Order cancelled: {0} is locked until {1} New York.", w.Name, NyText(st.LockUntilUtc)));
				}
			}
			if (positions.Count > 0 && (now - w.LastFlattenUtc).TotalSeconds >= ReflattenSeconds)
			{
				w.LastFlattenUtc = now;
				List<Instrument> instruments = Instruments(positions, new List<Order>());
				actions.Add(() => a.Flatten(instruments));
				if ((now - w.LastReflattenLogUtc).TotalSeconds >= 30)
				{
					w.LastReflattenLogUtc = now;
					List<string> held = new List<string>();
					foreach (PosSnap p in positions)
						held.Add((p.Long ? "long " : "short ") + p.Qty + " " + p.Key);
					Log(w.Name + " is locked but holds " + string.Join(", ", held.ToArray()) + ", so it's being closed.");
				}
			}
		}

		// A market order on the other side of an open position, no bigger than it: the close that
		// Flatten sends, which must be allowed through.
		private static bool IsClosing(Order o, List<PosSnap> positions)
		{
			if (o.OrderType != OrderType.Market || o.Instrument == null)
				return false;
			bool buy = o.OrderAction == OrderAction.Buy || o.OrderAction == OrderAction.BuyToCover;
			foreach (PosSnap p in positions)
				if (p.Key == o.Instrument.FullName)
					return p.Long != buy && o.Quantity <= p.Qty;
			return false;
		}

		private static List<Instrument> Instruments(List<PosSnap> positions, List<Order> orders)
		{
			List<Instrument> list = new List<Instrument>();
			HashSet<string> keys = new HashSet<string>();
			foreach (PosSnap p in positions)
				if (p.Instrument != null && keys.Add(p.Key))
					list.Add(p.Instrument);
			foreach (Order o in orders)
				if (o.Instrument != null && keys.Add(o.Instrument.FullName ?? ""))
					list.Add(o.Instrument);
			return list;
		}

		// The position worked out from the fills should match NinjaTrader's. If they disagree for 5 seconds
		// with no fill in between (a fill missed while disconnected, say), take NinjaTrader's.
		private void Resync(Watch w, List<PosSnap> positions, DateTime now)
		{
			Dictionary<string, PosSnap> actual = new Dictionary<string, PosSnap>();
			foreach (PosSnap p in positions)
				actual[p.Key] = p;
			bool mismatch = false;
			foreach (PosSnap p in positions)
			{
				Pos t;
				if (!w.Tracked.TryGetValue(p.Key, out t) || t.Qty != (p.Long ? p.Qty : -p.Qty))
					mismatch = true;
			}
			foreach (KeyValuePair<string, Pos> kv in w.Tracked)
				if (kv.Value.Qty != 0 && !actual.ContainsKey(kv.Key))
					mismatch = true;
			if (!mismatch)
			{
				w.MismatchSinceUtc = DateTime.MinValue;
				return;
			}
			if (w.MismatchSinceUtc == DateTime.MinValue || w.LastExecUtc >= w.MismatchSinceUtc)
			{
				w.MismatchSinceUtc = now;
				return;
			}
			if ((now - w.MismatchSinceUtc).TotalSeconds < ResyncSeconds)
				return;
			w.MismatchSinceUtc = DateTime.MinValue;
			foreach (KeyValuePair<string, Pos> kv in w.Tracked)
				if (!actual.ContainsKey(kv.Key))
				{
					kv.Value.Qty = 0;
					kv.Value.Avg = 0;
				}
			List<string> held = new List<string>();
			foreach (PosSnap p in positions)
			{
				w.Tracked[p.Key] = new Pos { Qty = p.Long ? p.Qty : -p.Qty, Avg = p.Avg };
				held.Add((p.Long ? "long " : "short ") + p.Qty + " " + p.Key);
			}
			Log(w.Name + ": the position from the fills didn't match NinjaTrader's, so NinjaTrader's is used: " + (held.Count == 0 ? "flat" : string.Join(", ", held.ToArray())) + ".");
		}

		private static bool IsActive(OrderState s)
		{
			return s == OrderState.Submitted || s == OrderState.Accepted || s == OrderState.Working
				|| s == OrderState.TriggerPending || s == OrderState.PartFilled
				|| s == OrderState.ChangePending || s == OrderState.ChangeSubmitted;
		}

		private static List<PosSnap> SnapPositions(Account a)
		{
			List<PosSnap> list = new List<PosSnap>();
			lock (a.Positions)
				foreach (Position p in a.Positions)
				{
					if (p == null || p.Instrument == null || p.Quantity <= 0)
						continue;
					if (p.MarketPosition != MarketPosition.Long && p.MarketPosition != MarketPosition.Short)
						continue;
					list.Add(new PosSnap { Instrument = p.Instrument, Key = p.Instrument.FullName ?? "", Long = p.MarketPosition == MarketPosition.Long, Qty = p.Quantity, Avg = p.AveragePrice });
				}
			return list;
		}

		private static List<Order> SnapActiveOrders(Account a, Order extra)
		{
			List<Order> list = new List<Order>();
			lock (a.Orders)
				foreach (Order o in a.Orders)
					if (o != null && IsActive(o.OrderState))
						list.Add(o);
			if (extra != null && IsActive(extra.OrderState) && !list.Contains(extra))
				list.Add(extra);
			return list;
		}

		// ---------------------------------------------------------------- days and limits

		private string DayKey(DateTime utc)
		{
			DateTime ny = ToNy(utc);
			return ny.AddHours(6).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		}

		private DateTime ToNy(DateTime utc)
		{
			if (newYork != null)
				return TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), newYork);
			return utc.AddHours(-5);
		}

		private static TimeZoneInfo FindNewYork()
		{
			foreach (string id in new[] { "Eastern Standard Time", "America/New_York" })
			{
				try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
				catch { }
			}
			return null;
		}

		private void RollLimits(string day)
		{
			if (limitsDay == day)
				return;
			bool first = limitsDay == "";
			limitsDay = day;
			todayLimit = fileSettings.Limit;
			todayHours = fileSettings.Hours;
			todayRearm = fileSettings.Rearm;
			todayAll = fileSettings.AllAccounts;
			todayNames = new HashSet<string>(fileSettings.Names, StringComparer.OrdinalIgnoreCase);
			if (!first)
			{
				SaveState();
				Log(string.Format(CultureInfo.InvariantCulture, "New trading day {0}: lock at a loss of {1}, for {2} hours; then again after another {3}. Protected accounts: {4}.",
					day, Money(todayLimit), Num(todayHours), Money(todayRearm), AccountsText()));
			}
		}

		private void RollDay(AcctState st, string day)
		{
			if (st.DayKey == day)
				return;
			if (st.DayKey != "" && (st.DayClosed != 0 || st.LocksToday > 0))
				Log(string.Format("{0}: trading day {1} ended with closed P&L {2}.", st.Name, st.DayKey, Money(st.DayClosed)));
			st.DayKey = day;
			st.DayClosed = 0;
			st.PnlAtUnlock = double.NaN;
			st.LocksToday = 0;
			SaveState();
		}

		// ---------------------------------------------------------------- settings file

		private static string DefaultSettingsText()
		{
			return string.Join("\r\n", new[]
			{
				"# PropSim Lockout settings. Save this file and the add-on picks up the change within a few seconds.",
				"# Stricter changes (a lower limit, a longer lock, a smaller loss after unlock, more accounts) apply at once.",
				"# Looser changes wait until the next 6 PM New York, so they can't be used to get out of a bad day.",
				"# See log.txt in this folder for what it did, and status.txt for each account's day so far.",
				"",
				"# Lock an account when its loss for the trading day (from 6 PM New York) reaches this many dollars:",
				"# closed trades minus commissions, plus the open position.",
				"DailyLossLimit=750",
				"",
				"# How many hours the lock lasts.",
				"LockHours=4",
				"",
				"# After a lock ends, lock again if the account loses this many more dollars that trading day.",
				"LossAfterUnlock=375",
				"",
				"# Accounts to protect, separated by commas, e.g. Accounts=ABC12345, ABC67890",
				"# Leave it blank to protect every account except Sim101 and Playback.",
				"Accounts=",
				""
			});
		}

		private void ReadSettingsFile(bool atStart)
		{
			string text;
			try
			{
				if (!File.Exists(settingsPath))
				{
					if (atStart)
						return;
					File.WriteAllText(settingsPath, DefaultSettingsText());
					Log("settings.txt was missing, so a new one with the default settings was written. Today's settings stay as they were.");
				}
				text = File.ReadAllText(settingsPath);
			}
			catch (Exception ex)
			{
				if (atStart)
					Log("Can't read " + settingsPath + ", so the defaults are used: " + ex.Message);
				return;
			}
			if (text == settingsText)
				return;
			settingsText = text;
			Settings s = ParseSettings(text);
			foreach (string problem in s.Problems)
				Log("settings.txt: " + problem);
			fileSettings = s;
			if (atStart || limitsDay == "")
				return;

			List<string> now = new List<string>(), later = new List<string>();
			if (s.Limit < todayLimit) { todayLimit = s.Limit; now.Add("limit " + Money(s.Limit)); }
			else if (s.Limit > todayLimit) later.Add("limit " + Money(s.Limit));
			if (s.Hours > todayHours) { todayHours = s.Hours; now.Add("lock " + Num(s.Hours) + " hours"); }
			else if (s.Hours < todayHours) later.Add("lock " + Num(s.Hours) + " hours");
			if (s.Rearm < todayRearm) { todayRearm = s.Rearm; now.Add("loss after unlock " + Money(s.Rearm)); }
			else if (s.Rearm > todayRearm) later.Add("loss after unlock " + Money(s.Rearm));
			if (s.AllAccounts)
			{
				if (!todayAll) { todayAll = true; now.Add("protect every account"); }
			}
			else
			{
				foreach (string n in s.Names)
					if (!Protected(n) && todayNames.Add(n))
						now.Add("protect " + n);
				bool fewer = todayAll;
				foreach (string n in todayNames)
					if (!s.Names.Contains(n))
						fewer = true;
				if (fewer)
					later.Add("protect only " + (s.Names.Count == 0 ? "no accounts" : string.Join(", ", new List<string>(s.Names).ToArray())));
			}
			if (now.Count > 0)
				Log("Settings changed, applied now: " + string.Join("; ", now.ToArray()) + ".");
			if (later.Count > 0)
				Log("Settings changed, from the next 6 PM New York (looser): " + string.Join("; ", later.ToArray()) + ".");
			SaveState();
		}

		private static Settings ParseSettings(string text)
		{
			Settings s = new Settings();
			string[] lines = text.Replace("\r", "").Split('\n');
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i].Trim();
				if (line.Length == 0 || line.StartsWith("#"))
					continue;
				int eq = line.IndexOf('=');
				if (eq <= 0)
				{
					s.Problems.Add("line " + (i + 1) + " isn't name=value, so it was ignored: " + line);
					continue;
				}
				string key = line.Substring(0, eq).Trim().ToLowerInvariant();
				string value = line.Substring(eq + 1).Trim();
				if (key == "accounts")
				{
					s.Names.Clear();
					foreach (string part in value.Split(','))
						if (part.Trim().Length > 0)
							s.Names.Add(part.Trim());
					s.AllAccounts = s.Names.Count == 0;
					continue;
				}
				double v;
				bool ok = double.TryParse(value.Replace("$", "").Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)
					&& v > 0 && !double.IsInfinity(v);
				if (key == "dailylosslimit")
				{
					if (ok) s.Limit = v;
					else s.Problems.Add("DailyLossLimit=" + value + " isn't a dollar amount above 0, so " + Money(s.Limit) + " is used.");
				}
				else if (key == "lockhours")
				{
					if (ok && v <= 168) s.Hours = v;
					else s.Problems.Add("LockHours=" + value + " isn't a number of hours from 0 to 168, so " + Num(s.Hours) + " is used.");
				}
				else if (key == "lossafterunlock")
				{
					if (ok) s.Rearm = v;
					else s.Problems.Add("LossAfterUnlock=" + value + " isn't a dollar amount above 0, so " + Money(s.Rearm) + " is used.");
				}
				else
					s.Problems.Add("unknown setting '" + line.Substring(0, eq).Trim() + "' was ignored.");
			}
			return s;
		}

		// ---------------------------------------------------------------- state, log and status files

		private void SaveState()
		{
			StringBuilder sb = new StringBuilder();
			sb.Append("# PropSim Lockout state, written by the add-on. Don't edit.\r\n");
			sb.Append(string.Format(CultureInfo.InvariantCulture, "limits|{0}|{1}|{2}|{3}|{4}\r\n", limitsDay,
				todayLimit.ToString("R", CultureInfo.InvariantCulture), todayHours.ToString("R", CultureInfo.InvariantCulture),
				todayRearm.ToString("R", CultureInfo.InvariantCulture), todayAll ? "*" : string.Join(";", new List<string>(todayNames).ToArray())));
			foreach (AcctState st in states.Values)
				sb.Append(string.Format(CultureInfo.InvariantCulture, "account|{0}|{1}|{2}|{3}|{4}|{5}|{6}\r\n", st.DayKey,
					st.DayClosed.ToString("R", CultureInfo.InvariantCulture),
					double.IsNaN(st.PnlAtUnlock) ? "-" : st.PnlAtUnlock.ToString("R", CultureInfo.InvariantCulture),
					st.LockUntilUtc == DateTime.MinValue ? "-" : st.LockUntilUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
					st.LockDayKey, st.LocksToday, st.Name));
			string tmp = statePath + ".tmp";
			try
			{
				File.WriteAllText(tmp, sb.ToString());
				if (File.Exists(statePath))
					File.Replace(tmp, statePath, null);
				else
					File.Move(tmp, statePath);
			}
			catch
			{
				try
				{
					File.Copy(tmp, statePath, true);
					File.Delete(tmp);
				}
				catch (Exception ex) { Log("Can't save state.txt: " + ex.Message); }
			}
		}

		private void ReadState()
		{
			string[] lines;
			try
			{
				if (!File.Exists(statePath))
					return;
				lines = File.ReadAllLines(statePath);
			}
			catch (Exception ex)
			{
				Log("Can't read state.txt: " + ex.Message);
				return;
			}
			string day = DayKey(UtcNow());
			foreach (string raw in lines)
			{
				string line = raw.Trim();
				if (line.StartsWith("limits|"))
				{
					string[] f = line.Split(new[] { '|' }, 6);
					double l, h, r;
					if (f.Length == 6 && f[1] == day && Dbl(f[2], out l) && Dbl(f[3], out h) && Dbl(f[4], out r))
					{
						limitsDay = day;
						todayLimit = Math.Min(l, fileSettings.Limit);
						todayHours = Math.Max(h, fileSettings.Hours);
						todayRearm = Math.Min(r, fileSettings.Rearm);
						todayAll = f[5] == "*" || fileSettings.AllAccounts;
						todayNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
						if (f[5] != "*")
							foreach (string n in f[5].Split(';'))
								if (n.Length > 0)
									todayNames.Add(n);
						todayNames.UnionWith(fileSettings.Names);
					}
				}
				else if (line.StartsWith("account|"))
				{
					string[] f = line.Split(new[] { '|' }, 8);
					double closed, atUnlock = double.NaN;
					int locks;
					if (f.Length != 8 || f[7].Length == 0 || !Dbl(f[2], out closed) || !int.TryParse(f[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out locks))
						continue;
					if (f[3] != "-" && !Dbl(f[3], out atUnlock))
						continue;
					DateTime until = DateTime.MinValue;
					if (f[4] != "-" && !DateTime.TryParseExact(f[4], "yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture,
						DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out until))
						continue;
					AcctState st = GetState(f[7]);
					st.DayKey = f[1];
					st.DayClosed = closed;
					st.PnlAtUnlock = atUnlock;
					st.LockUntilUtc = until;
					st.LockDayKey = f[5];
					st.LocksToday = locks;
				}
			}
		}

		private static bool Dbl(string s, out double v)
		{
			return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v);
		}

		private void WriteStatus()
		{
			string text;
			lock (gate)
			{
				DateTime now = UtcNow();
				lastStatus = now;
				StringBuilder sb = new StringBuilder();
				sb.Append(string.Format(CultureInfo.InvariantCulture, "PropSim Lockout at {0} New York (trading day {1}).\r\n", NyText(now), limitsDay));
				sb.Append(string.Format(CultureInfo.InvariantCulture, "Locks at a loss of {0} for {1} hours; after a lock ends, again after another {2}.\r\n",
					Money(todayLimit), Num(todayHours), Money(todayRearm)));
				sb.Append("Protected: " + AccountsText() + ". Settings: " + settingsPath + "\r\n\r\n");
				List<string> names = new List<string>();
				Dictionary<string, Watch> byName = new Dictionary<string, Watch>(StringComparer.OrdinalIgnoreCase);
				foreach (Watch w in watches.Values)
				{
					byName[w.Name] = w;
					names.Add(w.Name);
				}
				foreach (AcctState st in states.Values)
					if (!byName.ContainsKey(st.Name) && st.LockUntilUtc > now)
						names.Add(st.Name);
				names.Sort(StringComparer.OrdinalIgnoreCase);
				foreach (string name in names)
				{
					AcctState st = GetState(name);
					Watch w;
					byName.TryGetValue(name, out w);
					double open = w == null ? 0 : w.Open;
					sb.Append(string.Format(CultureInfo.InvariantCulture, "{0} ({1}): day P&L {2} = closed {3} + open {4}.",
						name, Protected(name) ? "protected" : "not protected", Money(st.DayKey == limitsDay ? st.DayClosed + open : open),
						Money(st.DayKey == limitsDay ? st.DayClosed : 0), Money(open)));
					if (st.LockUntilUtc > now)
						sb.Append(" LOCKED until " + NyText(st.LockUntilUtc) + " New York.");
					else if (Protected(name))
						sb.Append(" Locks at " + Money(Threshold(st)) + ".");
					if (w != null && !double.IsNaN(w.NtRealized))
						sb.Append(" (NinjaTrader's Realized column: " + Money(w.NtRealized) + ".)");
					if (w == null)
						sb.Append(" (not connected)");
					sb.Append("\r\n");
				}
				text = sb.ToString();
			}
			try { File.WriteAllText(statusPath, text); } catch { }
		}

		// Log lines and pop-ups are queued while the engine's lock is held and sent by Flush() after it's released.
		private void Log(string text)
		{
			lock (gate)
				pendingLines.Add(NyText(UtcNow()) + "  " + text);
		}

		private void Popup(string text)
		{
			lock (gate)
				pendingMessages.Add(new[] { Title, text });
		}

		private void Flush()
		{
			List<string> lines;
			List<string[]> messages;
			lock (gate)
			{
				if (pendingLines.Count == 0 && pendingMessages.Count == 0)
					return;
				lines = new List<string>(pendingLines);
				messages = new List<string[]>(pendingMessages);
				pendingLines.Clear();
				pendingMessages.Clear();
			}
			if (lines.Count > 0)
			{
				lock (fileGate)
				{
					try { File.AppendAllText(logPath, string.Join("\r\n", lines.ToArray()) + "\r\n"); } catch { }
				}
				Action<string> output = Output;
				if (output != null)
					foreach (string line in lines)
					{
						try { output("PropSim Lockout: " + line.Substring(line.IndexOf("  ", StringComparison.Ordinal) + 2)); } catch { }
					}
			}
			Action<string, string> message = Message;
			if (message != null)
				foreach (string[] m in messages)
				{
					try { message(m[0], m[1]); } catch { }
				}
		}

		private string NyText(DateTime utc)
		{
			return ToNy(utc).ToString("ddd d MMM h:mm tt", CultureInfo.InvariantCulture);
		}

		private static string Money(double v)
		{
			return (v < 0 ? "-$" : "$") + Math.Abs(v).ToString("#,0.00", CultureInfo.InvariantCulture);
		}

		private static string Num(double v)
		{
			return v.ToString("0.##", CultureInfo.InvariantCulture);
		}
	}
}
