using System;
using System.Collections;
using UnityEngine;

namespace StickyPeerSort
{
    // The scene root owns presentation and lifecycle, but contains no puzzle rules or undo logic.
    [SelectionBase]
    public sealed class GameController : MonoBehaviour, ICoroutineRunner
    {
        public LevelDefinition[] levels;
        public GameBalanceConfig balanceConfig;
        public GameplayUI ui;
        public GameAudioConfig audioConfig;
        public string progressKey;
        GameplayCoordinator gameplay;
        GameplayContext context;
        MovePresentationPlayer presentation;
        IGameFeedback feedback = new SilentFeedback();
        public GameBalanceConfig balance
        {
            get => balanceConfig;
            set { balanceConfig = value; if (context != null) context.Balance = value; }
        }
        public GameSession Session => context?.Session;
        public SaveService Save { get; private set; }
        public bool IsAnimating => presentation != null && presentation.IsBusy;
        public bool CanTap => gameplay != null && gameplay.CanTap;
        public PuzzleEventKind? PresentationPhase => presentation?.Phase;
        public event Action<PuzzleEvent> PresentationEventFinished;
        public IGameFeedback Feedback
        {
            get => feedback;
            set { feedback = value ?? new SilentFeedback(); if (presentation != null) presentation.Feedback = feedback; }
        }
        void Start()
        {
            Application.targetFrameRate = 60; Application.runInBackground = true; Screen.orientation = ScreenOrientation.Portrait;
            if (CaptureMode) progressKey = "ad_capture";   // ad scenes never touch the player's save
            Save = new SaveService(balance.startingBoosters, progressKey);
            if (Application.isEditor && !CaptureMode)
            {
                Save.ResetTutorial(TutorialLesson.Peel);
            }
            context = new GameplayContext(Save.Data, balance);
            var audio = GetComponent<GameAudioFeedback>() ?? gameObject.AddComponent<GameAudioFeedback>();
            audio.Initialize(audioConfig, ui); ui.AudioFeedback = audio;
            if (CaptureMode && audio.Muted) audio.ApplyMuted(false);   // ad footage always has sound
            audioForCapture = audio;
            if (feedback is SilentFeedback) feedback = audio;
            var celebration = GetComponent<GameCelebration>() ?? gameObject.AddComponent<GameCelebration>();
            celebration.Initialize(ui); ui.Celebration = celebration;
            var peelFeel = GetComponent<PeelFeedback>() ?? gameObject.AddComponent<PeelFeedback>();
            peelFeel.Initialize(ui, balance); ui.PeelFeel = peelFeel;
            presentation = new MovePresentationPlayer(ui, context, this) { Feedback = feedback };
            var boosters = new GameplayBoosters(Save, new BoundedPuzzleSolver());
            gameplay = new GameplayCoordinator(context, new LevelRepository(levels), new GameSessionFactory(), Save, boosters, presentation, ui);
            ui.Initialize(context, gameplay); ui.BindCommands(gameplay);
            presentation.EventFinished += ForwardPresentationEvent;
            if (CaptureMode) { ReloadCaptureLevel(); return; }   // ad footage: fixed level, no tutorial/tips/booster popups
            gameplay.LoadDisplayLevel(Save.Data.currentLevel);   // spec: save level progress; a board in progress is not saved
            var tutorial = GetComponent<GameTutorialGuide>();
            if (tutorial == null) tutorial = gameObject.AddComponent<GameTutorialGuide>();
            tutorial.Initialize(this, Save);
            var tips = GetComponent<GameTipsGuide>();
            if (tips == null) tips = gameObject.AddComponent<GameTipsGuide>();
            tips.Initialize(this, Save);
        }
        // ---------- ad capture (set by AdCaptureRig before Start; never on in the shipped Game scene) ----------
        public bool CaptureMode { get; set; }
        public int CaptureLevel { get; set; } = 1;
        GameAudioFeedback audioForCapture;
        public bool SoundMuted => audioForCapture != null && audioForCapture.Muted;
        // Loads the capture level from scratch; boosters due by then are granted silently so no "NEW BOOSTER" popup covers the board.
        public void ReloadCaptureLevel()
        {
            int level = Mathf.Max(1, CaptureLevel);
            for (int b; (b = BoosterUnlocks.Pending(balance, Save.Data, level)) >= 0;) BoosterUnlocks.Grant(balance, Save.Data, b);
            gameplay.LoadDisplayLevel(level);
        }
        void ForwardPresentationEvent(PuzzleEvent e) { PresentationEventFinished?.Invoke(e); }
        public void LoadLevel(int index) { gameplay.LoadLevel(index); }
        public void Restart() { gameplay.RestartLevel(); }
        public void Tap(int index) { gameplay.Tap(index); }
        public void TapAt(Vector2 point) { gameplay.TapAt(point); }
        public void Undo() { gameplay.Undo(); }
        public void Extra() { gameplay.Extra(); }
        public void Hint() { gameplay.Hint(); }
        public void Shuffle() { gameplay.Shuffle(); }
        public void Run(IEnumerator routine) { StartCoroutine(routine); }
        public void CancelAll() { StopAllCoroutines(); }
        void OnApplicationPause(bool paused) { gameplay?.Suspend(paused); }
        void OnDestroy()
        {
            if (presentation != null) presentation.EventFinished -= ForwardPresentationEvent;
            if (ui != null) ui.UnbindCommands(); gameplay?.Dispose(); Save?.Flush();
        }
    }
}
