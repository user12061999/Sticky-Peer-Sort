using System;
namespace StickyPeerSort
{
    // Partner 24/11: boosters open one by one as the player progresses instead of all four from level 1.
    // Index order everywhere: 0 Undo, 1 Hint, 2 + Slot, 3 Mix. Unlock level 0 (or a missing entry) = always open.
    public static class BoosterUnlocks
    {
        public const int Count = 4;
        public static readonly string[] Titles = { "UNDO", "HINT", "+ SLOT", "MIX" };
        public static readonly string[] Descriptions =
        {
            "Takes back your last move.",
            "Shows a sticker that is safe to peel next.",
            "Adds one extra waiting slot for this level.",
            "Mixes the board into a new solvable layout.",
        };
        // Raised after a booster is introduced (gift granted, popup shown); the tips guide points at the button afterwards.
        public static event Action<int> Introduced;

        public static int Level(GameBalanceConfig balance, int booster)
        {
            var levels = balance != null ? balance.boosterUnlockLevels : null;
            return levels != null && booster >= 0 && booster < levels.Length ? Math.Max(0, levels[booster]) : 0;
        }
        public static int Gift(GameBalanceConfig balance, int booster)
        {
            var gifts = balance != null ? balance.boosterUnlockGifts : null;
            return gifts != null && booster >= 0 && booster < gifts.Length ? Math.Max(0, gifts[booster]) : 0;
        }
        public static bool Open(GameBalanceConfig balance, int booster, int level) { return level >= Level(balance, booster); }
        // First booster whose unlock level has been reached but which was never introduced on this save, or -1.
        public static int Pending(GameBalanceConfig balance, SaveData data, int level)
        {
            for (int i = 0; i < Count; i++)
                if (Level(balance, i) > 0 && level >= Level(balance, i) && (data.boostersIntroduced & (1 << i)) == 0) return i;
            return -1;
        }
        // Marks the booster as introduced and adds its free uses. Returns the gift.
        public static int Grant(GameBalanceConfig balance, SaveData data, int booster)
        {
            data.boostersIntroduced |= 1 << booster; int gift = Gift(balance, booster);
            switch (booster)
            {
                case 0: data.undo += gift; break;
                case 1: data.hint += gift; break;
                case 2: data.extraSlot += gift; break;
                case 3: data.shuffle += gift; break;
            }
            return gift;
        }
        public static void RaiseIntroduced(int booster) { var handler = Introduced; if (handler != null) handler(booster); }
    }
}
