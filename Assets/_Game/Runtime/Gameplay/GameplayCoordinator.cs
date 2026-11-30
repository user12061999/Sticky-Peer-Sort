using System;
using UnityEngine;
namespace StickyPeerSort
{
    // Application flow. Dependencies are ports; this class does not know about Unity UI or coroutines.
    public sealed class GameplayCoordinator : IGameplayCommands, IStickerPeelInput, IDisposable
    {
        readonly GameplayContext context;
        readonly ILevelRepository levels;
        readonly IGameSessionFactory sessions;
        readonly IProgressStore progress;
        readonly IGameplayBoosters boosters;
        readonly IMovePresenter presenter;
        readonly IGameplayScreen screen;
        int levelIndex;
        int peeling = -1;
        GameSession Session => context.Session;
        public bool CanTap => peeling < 0 && Session != null && !presenter.BlocksInput && !screen.HasModal && Session.State == GameplayState.Playing;
        bool Available => CanTap && !presenter.IsBusy;
        public bool CommitBlocked => presenter.BlocksInput;
        public GameplayCoordinator(GameplayContext context, ILevelRepository levels, IGameSessionFactory sessions,
            IProgressStore progress, IGameplayBoosters boosters, IMovePresenter presenter, IGameplayScreen screen)
        {
            this.context = context; this.levels = levels; this.sessions = sessions; this.progress = progress;
            this.boosters = boosters; this.presenter = presenter; this.screen = screen;
            presenter.Drained += OnPresentationDrained;
        }
        public void LoadLevel(int index) { Load(Mathf.Clamp(index, 0, levels.Count - 1) + 1); }
        // Displayed level n plays board data ((n - 1) mod count) + 1, so the campaign loops indefinitely (spec: stage scope).
        public void LoadDisplayLevel(int display) { Load(Mathf.Max(1, display)); }
        void Load(int display)
        {
            peeling = -1;
            presenter.Reset(); levelIndex = (display - 1) % Mathf.Max(1, levels.Count); context.DisplayLevel = display;
            context.Session = sessions.Create(levels.Get(levelIndex)); screen.HideModal();
            int unlocked = GrantNextBooster(); screen.Render();
            if (unlocked >= 0) IntroduceBooster(unlocked);
        }
        // ---------- gradual booster unlocks (partner 24/11) ----------
        bool Open(int booster) { return BoosterUnlocks.Open(context.Balance, booster, context.DisplayLevel); }
        int GrantNextBooster()
        {
            int booster = BoosterUnlocks.Pending(context.Balance, progress.Data, context.DisplayLevel);
            if (booster >= 0) { BoosterUnlocks.Grant(context.Balance, progress.Data, booster); progress.Flush(); }
            return booster;
        }
        // One popup per newly opened booster; an older save that skipped several unlock levels gets them one after another.
        void IntroduceBooster(int booster)
        {
            int gift = BoosterUnlocks.Gift(context.Balance, booster);
            screen.ShowModal("NEW BOOSTER: " + BoosterUnlocks.Titles[booster],
                BoosterUnlocks.Descriptions[booster] + (gift > 0 ? "\nHere " + (gift == 1 ? "is 1 free use" : "are " + gift + " free uses") + " to start!" : ""),
                "GOT IT", () =>
                {
                    screen.HideModal(); BoosterUnlocks.RaiseIntroduced(booster);
                    int next = GrantNextBooster(); screen.SynchronizeAfterMoves();
                    if (next >= 0) IntroduceBooster(next);
                }, null, null);
        }
        public void RestartLevel()
        {
            if (context.DisplayLevel == levelIndex + 1) ResetTutorialForLevel(levelIndex);   // first pass only: tutorials are shown on first introduction
            Load(context.DisplayLevel);
        }
        void ResetTutorialForLevel(int index)
        {
            if (index == 0) progress.ResetTutorial(TutorialLesson.Peel);
            else if (index == 2) progress.ResetTutorial(TutorialLesson.Mystery);
            else if (index == 4) progress.ResetTutorial(TutorialLesson.Lock);
        }
        public void Tap(int index)
        {
            if (!CanTap) return;
            if (!Session.Select(index)) { screen.RejectSticker(index); return; }
            presenter.Enqueue(new MovePresentation(Session));
        }
        public void TapAt(Vector2 point) { if (CanTap) Tap(BoardGeometry.Hit(Session, point)); }
        // A sheet change only delays the commit (CommitBlocked): the peel itself starts at once and holds short of detaching.
        public bool TryBeginPeel(int index)
        {
            if (peeling >= 0 || Session == null || screen.HasModal || Session.State != GameplayState.Playing) return false;
            if (!Session.Legal(index) || presenter.HoldsSticker(index)) return false;
            peeling = index; return true;
        }
        public bool CommitPeel(int index)
        {
            if (peeling != index) return false;
            peeling = -1;
            if (!CanTap || !Session.Legal(index)) return false;
            Tap(index); return true;
        }
        public void CancelPeel(int index) { if (peeling == index) peeling = -1; }
        public bool StickerAnimating(int index) { return presenter.HoldsSticker(index); }
        // Partner 26/11 (round 4): the undone sticker flies back from its sheet or holding slot to its board spot.
        public void Undo()
        {
            if (!Open(0) || peeling >= 0 || presenter.IsBusy) return;
            var flights = presenter as IUndoPresenter; var capture = flights != null ? flights.CaptureUndo(Session) : null;
            if (!boosters.Undo(Session, context.Balance)) return;
            screen.HideModal(); screen.Render();
            if (flights != null) flights.PlayUndo(capture, Session);
        }
        public void Extra() { if (Open(2) && peeling < 0 && !presenter.IsBusy && boosters.Extra(Session, context.Balance)) screen.Render(); }
        public void Hint()
        {
            if (!Available || !Open(1)) return; int index;
            if (boosters.Hint(Session, context.Balance, out index)) screen.HighlightSticker(index);
            else screen.Notify("No verified path found. Undo or restart to try another order.");
        }
        public void Shuffle()
        {
            if (!Available || !Open(3)) return; GameSession shuffled;
            if (boosters.Shuffle(Session, context.Balance, out shuffled)) { context.Session = shuffled; screen.Render(); }
            else screen.Notify("No safe shuffle found. Try a hint.");
        }
        void OnPresentationDrained()
        {
            screen.SynchronizeAfterMoves();
            if (Session.State == GameplayState.Win)
            {
                bool reward = progress.Complete(Session.Level); screen.SynchronizeAfterMoves();
                int next = context.DisplayLevel + 1; progress.Data.currentLevel = next; progress.Flush();
                screen.ShowModal("COLLECTION COMPLETE!", reward ? "+" + Session.Level.coinReward + " coins. Album updated." : "Great sorting! Collection already in your album.",
                    "NEXT LEVEL", () => LoadDisplayLevel(next), "RETRY", RestartLevel);
            }
            else if (Session.State == GameplayState.Fail)
                screen.ShowModal("TRAY FULL!", "All " + Session.Capacity + " waiting slots are occupied (" + Session.Buffer.Count + " / " + Session.Capacity + ")." + (Open(0) ? "\nUndo the last move or retry." : "\nRetry with a different order."), "RETRY", RestartLevel, Open(0) ? "UNDO" : null, UndoFromFail);
        }
        void UndoFromFail()
        {
            screen.HideModal(); Undo();
            if (Session.State == GameplayState.Fail) screen.ShowModal("NO UNDO LEFT", "Restart for a fresh tray.", "RETRY", RestartLevel, Open(2) ? "+ SLOT" : null, ExtraFromFail);
        }
        void ExtraFromFail()
        {
            if (!context.Balance.boostersEnabled || progress.Data.extraSlot <= 0)
            { screen.ShowModal("NO EXTRA SLOTS LEFT", "Restart to try another order.", "RETRY", RestartLevel, Open(0) ? "UNDO" : null, UndoFromFail); return; }
            screen.HideModal(); Extra();
        }
        public void ConfirmRestart()
        {
            if (!Available) return; Session.Pause(true);
            screen.ShowModal("RESTART LEVEL?", "Your current board will be reset.", "RESTART", RestartLevel, "KEEP PLAYING", Resume);
        }
        public void Pause()
        {
            if (!Available) return; Session.Pause(true);
            screen.ShowModal("PAUSED", "Album: " + progress.Data.highestCompleted + " / " + levels.Count + " levels.\nUnlocked level: " + progress.Data.unlockedLevel,
                "RESUME", Resume, "CONTINUE SAVED", () => LoadDisplayLevel(progress.Data.currentLevel));
        }
        void Resume() { screen.HideModal(); Session.Pause(false); }
        public void Suspend(bool paused) { progress.Flush(); if (paused) peeling = -1; if (paused && Available) Pause(); }
        public void Dispose() { peeling = -1; presenter.Drained -= OnPresentationDrained; presenter.Reset(); }
    }
}
