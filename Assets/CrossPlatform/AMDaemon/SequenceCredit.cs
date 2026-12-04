using System;
using System.Diagnostics;
using Maimai.CrossPlatform.Core;

namespace AMDaemon
{
    public static class Sequence
    {
        private const string Key = "sequence_bookkeeping";
        private static readonly bool[] playing = new bool[2];
        private static readonly Stopwatch clock = new Stopwatch();
        private static TimeSpan previousTime, lastFlush;
        public static SequenceBookkeeping Bookkeeping { get; } = new SequenceBookkeeping();
        internal static TimeSpan TotalTime => previousTime + clock.Elapsed;
        public static bool IsTest { get; private set; }
        public static bool BeginPlay(int playerIndex) => SetPlaying(playerIndex, true);
        public static bool EndPlay(int playerIndex) => SetPlaying(playerIndex, false);
        public static bool IsPlaying(int playerIndex) => (uint)playerIndex < playing.Length && playing[playerIndex];
        private static bool SetPlaying(int index, bool value)
        {
            if ((uint)index >= playing.Length) return false;
            playing[index] = value;
            return true;
        }
        public static bool BeginTest() { IsTest = true; return true; }
        public static bool EndTest() { IsTest = false; return true; }
        internal static void RestartClock()
        {
            lastFlush = previousTime = TimeSpan.Zero;
            if (Core.Storage.TryRead(Key, out var data) && long.TryParse(global::System.Text.Encoding.UTF8.GetString(data), out long ticks) && ticks >= 0)
                previousTime = TimeSpan.FromTicks(ticks);
            clock.Restart();
        }
        internal static void Tick()
        {
            if ((clock.Elapsed - lastFlush).TotalMinutes >= 1) Flush();
        }
        internal static void Flush()
        {
            if (!Core.IsReady) return;
            Core.Storage.Write(Key, global::System.Text.Encoding.UTF8.GetBytes(TotalTime.Ticks.ToString(global::System.Globalization.CultureInfo.InvariantCulture)));
            lastFlush = clock.Elapsed;
        }
        public static bool ClearBackup()
        {
            if (!Core.IsReady) return false;
            Core.Storage.Delete(Key);
            RestartClock();
            return true;
        }
    }
    public sealed class SequenceBookkeeping { public TimeSpan TotalTime => Sequence.TotalTime; }

    public static class Credit
    {
        private const string Key = "credit_bookkeeping";
        internal sealed class Ledger
        {
            internal uint Balance;
            internal uint[] Coins = new uint[2];
            internal uint Service;
        }
        internal static Ledger State { get; private set; } = new Ledger();
        public static CreditBookkeeping Bookkeeping { get; } = new CreditBookkeeping();
        public static CreditConfig Config { get; } = new CreditConfig();
        public static LazyCollection<CreditUnit> Players { get; } = LazyCollection<CreditUnit>.Of(new CreditUnit(), new CreditUnit());
        public static Func<CreditSound, bool> CoinInHook { get; set; }
        internal static void Reload()
        {
            State = new Ledger();
            if (!Core.Storage.TryRead(Key, out var data)) return;
            try { FieldSnapshot.Restore(State, data); }
            catch (Exception ex) { Core.ExceptionHook?.Invoke(new DaemonException(ex.Message)); }
        }
        internal static void Save() => Core.Storage.Write(Key, FieldSnapshot.Capture(State));
        public static bool InsertCoin(int slot = 0)
        {
            if (!Core.IsReady || (uint)slot >= State.Coins.Length || Players[0].AddableCoin == 0) return false;
            State.Coins[slot]++;
            State.Balance++;
            Save();
            CoinInHook?.Invoke(CreditSound.Credit);
            return true;
        }
        public static bool InsertServiceCredit()
        {
            if (!Core.IsReady || Players[0].AddableCoin == 0) return false;
            State.Service++;
            State.Balance++;
            Save();
            return true;
        }
        public static bool ClearBackup()
        {
            if (!Core.IsReady) return false;
            Core.Storage.Delete(Key);
            State = new Ledger();
            return true;
        }
    }
    public sealed class CreditUnit
    {
        public uint Credit => AMDaemon.Credit.State.Balance;
        public uint Remain => 0;
        public bool IsZero => !IsFreePlay && Credit == 0;
        public uint AddableCoin => (uint)int.MaxValue - Credit;
        public uint CoinToCredit => 1;
        public bool IsFreePlay => CrossPlatformRuntimeConfig.Current.FreePlay;
        public LazyCollection<uint> GameCosts { get; } = LazyCollection<uint>.Of(1, 2, 2);
        public bool IsGameCostEnough(int gameCostIndex) => (uint)gameCostIndex < GameCosts.Count && (IsFreePlay || Credit >= GameCosts[gameCostIndex]);
        public bool PayGameCost(int gameCostIndex) => PayGameCost(gameCostIndex, 1);
        public bool PayGameCost(int gameCostIndex, int count)
        {
            if ((uint)gameCostIndex >= GameCosts.Count || count < 0) return false;
            if (IsFreePlay) return true;
            ulong cost = (ulong)GameCosts[gameCostIndex] * (uint)count;
            if (!Core.IsReady || cost > Credit) return false;
            AMDaemon.Credit.State.Balance -= (uint)cost;
            AMDaemon.Credit.Save();
            return true;
        }
    }
    public sealed class CreditBookkeeping
    {
        public LazyCollection<uint> Coins { get; } = new LazyCollection<uint>(() => 2, i => Credit.State.Coins[i]);
        public uint TotalCoin => Coins[0] + Coins[1];
        public uint CoinCredit => TotalCoin;
        public uint ServiceCredit => Credit.State.Service;
        public uint EMoneyCoin => 0;
        public uint EMoneyCredit => 0;
    }
    public sealed class CreditConfig { public uint CoinAmount => 100; }
}
