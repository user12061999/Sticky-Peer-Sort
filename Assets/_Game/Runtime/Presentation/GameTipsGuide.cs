using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace StickyPeerSort
{
    // Spec "Tutorial" 2–5 and "Recurring drag guide". Non-blocking: nothing here selects a sticker or changes rules.
    // - Level 1 tips (once each, saved): auto move to the sheet, sheet completion/replacement, holding area, auto collection
    //   from the holding area. If the player has not used the holding area after the first sheet swap, a hand points at a
    //   sticker whose sheet is not shown yet.
    // - Recurring drag guide: every level until its first successful peel, a standalone tap on an available sticker shows the
    //   hand + trail at that sticker's edge after a short delay; any drag start hides it or cancels the pending one.
    // - Idle drag guide (partner 24/11): level 1 shows the hand again every time the player goes idleGuideDelayLevelOne
    //   seconds without starting a peel; later levels show it once if no peel has started idleGuideDelayLater seconds in.
    //   Only a drag start resets the timer (taps do not); popups, lessons, animations and other hands pause it.
    // - Booster unlock: after the introduction popup closes, a hand taps on the new booster button for a moment.
    public sealed class GameTipsGuide : MonoBehaviour
    {
        GameController controller;
        SaveService save;
        GameplayUI ui;
        GameTutorialGuide tutorial;
        GameSession session;
        bool firstPeelDone;
        int pendingTap = -1; float pendingAt;
        float idle; bool levelPeelStarted;
        int boosterIntro = -1; RectTransform boosterPointer, boosterTarget; float boosterPointerStarted;
        RectTransform hintRoot, hintHand; readonly List<Image> trail = new List<Image>(); int hintIndex = -1; float hintStarted; bool hintPersistent;
        Vector2 hintOutward;
        RectTransform toastRoot; CanvasGroup toastGroup; TextMeshProUGUI toastText; float toastUntil;
        readonly Queue<KeyValuePair<string, float>> queued = new Queue<KeyValuePair<string, float>>();   // tips never overwrite each other
        readonly HashSet<int> waited = new HashSet<int>();
        readonly Vector3[] corners = new Vector3[4];
        public bool DragGuideVisible => hintRoot != null && hintRoot.gameObject.activeSelf && !hintPersistent;
        public int BoosterHintIndex => hintRoot != null && boosterHint ? hintIndex : -1;
        bool boosterHint;
        public bool ToastVisible => toastRoot != null && toastGroup.alpha > .01f;
        public string ToastMessage => toastText != null ? toastText.text : "";

        public void Initialize(GameController owner, SaveService progress)
        {
            Unsubscribe();
            controller = owner; save = progress; ui = owner.ui; tutorial = owner.GetComponent<GameTutorialGuide>();
            owner.PresentationEventFinished += OnEvent;
            PeelSignals.StandaloneTap += OnTap; PeelSignals.DragStarted += OnDragStarted; PeelSignals.PeelCompleted += OnPeelCompleted;
            PeelSignals.Hinted += OnHintBooster; PeelSignals.Message += OnMessage;
            BoosterUnlocks.Introduced += OnBoosterIntroduced;
        }
        void Unsubscribe()
        {
            if (controller != null) controller.PresentationEventFinished -= OnEvent;
            PeelSignals.StandaloneTap -= OnTap; PeelSignals.DragStarted -= OnDragStarted; PeelSignals.PeelCompleted -= OnPeelCompleted;
            PeelSignals.Hinted -= OnHintBooster; PeelSignals.Message -= OnMessage;
            BoosterUnlocks.Introduced -= OnBoosterIntroduced;
        }
        void OnDestroy() { Unsubscribe(); }

        bool Done(TutorialLesson lesson) => (save.Data.completedTutorials & (int)lesson) != 0;
        bool LevelOne => session != null && session.Level.levelNumber == 1 && controller.balance.tutorialsEnabled;

        void Update()
        {
            if (controller == null || controller.Session == null) return;
            if (session != controller.Session) { session = controller.Session; firstPeelDone = false; pendingTap = -1; waited.Clear(); HideHint(); idle = 0; levelPeelStarted = false; }
            bool busy = ui.HasModal || session.State != GameplayState.Playing || (tutorial != null && tutorial.IsVisible);
            if (pendingTap >= 0 && Time.unscaledTime >= pendingAt)
            {
                int index = pendingTap; pendingTap = -1;
                if (!busy && !firstPeelDone && session.Legal(index)) ShowHint(index, false);
            }
            if (hintRoot != null)
            {
                bool expired = !hintPersistent && Time.unscaledTime - hintStarted > controller.balance.dragGuideDuration;
                if (expired || busy || hintIndex < 0 || !session.Legal(hintIndex)) HideHint();
                else AnimateHint();
            }
            UpdateIdleGuide(busy);
            UpdateBoosterPointer();
            // Level 1 shows its third sheet as soon as the first one completes, so the holding lesson is offered right after the first
            // automatic move, while a sticker without a displayed sheet still exists.
            if (!busy && hintRoot == null && LevelOne && Done(TutorialLesson.AutoMove) && !Done(TutorialLesson.Holding) && !controller.IsAnimating && !ToastVisible)
                PointAtHoldingCandidate();
            if (queued.Count > 0 && (toastRoot == null || Time.unscaledTime >= toastUntil && toastGroup.alpha <= .01f)) { var nextTip = queued.Dequeue(); Show(nextTip.Key, nextTip.Value); }
            if (toastRoot != null)
            {
                // The tip draws above everything (own Canvas), so it steps aside while a popup is open and resumes its time after.
                if (ui.HasModal && Time.unscaledTime < toastUntil) toastUntil += Time.unscaledDeltaTime;
                float target = Time.unscaledTime < toastUntil && !ui.HasModal && !(tutorial != null && tutorial.IsVisible) ? 1 : 0;
                toastGroup.alpha = Mathf.MoveTowards(toastGroup.alpha, target, Time.unscaledDeltaTime * 5);
            }
        }

        // ---------- recurring drag guide ----------
        void OnTap(int index)
        {
            if (controller != null && session != controller.Session) { session = controller.Session; firstPeelDone = false; waited.Clear(); HideHint(); idle = 0; levelPeelStarted = false; }
            if (session == null || firstPeelDone || !session.Legal(index)) return;
            pendingTap = index; pendingAt = Time.unscaledTime + controller.balance.dragGuideDelay;
            if (hintRoot != null && !hintPersistent) HideHint();
        }
        void OnDragStarted(int index) { pendingTap = -1; idle = 0; levelPeelStarted = true; if (hintRoot != null) HideHint(); }
        void UpdateIdleGuide(bool busy)
        {
            if (!controller.balance.tutorialsEnabled || !LevelOne && levelPeelStarted) { idle = 0; return; }
            bool dragging = false;
            foreach (var view in ui.stickerViews.Values)
                if (view.DragPeel != null && (view.DragPeel.IsPeeling || view.DragPeel.IsReturning)) { dragging = true; break; }
            if (busy || dragging || controller.IsAnimating || hintRoot != null || boosterPointer != null) return;   // paused, not reset
            idle += Time.unscaledDeltaTime;
            if (idle < (LevelOne ? controller.balance.idleGuideDelayLevelOne : controller.balance.idleGuideDelayLater)) return;
            idle = 0; int pick = IdleCandidate();
            if (pick >= 0) ShowHint(pick, false);
        }
        // A peelable sticker, preferably one whose sheet is on screen (it flies there), topmost first.
        int IdleCandidate()
        {
            int best = -1; bool bestTarget = false;
            for (int i = 0; i < session.Stickers.Count; i++)
            {
                if (session.Stickers[i].location != StickerLocation.Board || !session.Legal(i) || !ui.stickerViews.ContainsKey(i)) continue;
                bool target = session.HasTarget(i);
                if (best < 0 || target && !bestTarget || target == bestTarget && session.Stickers[i].order > session.Stickers[best].order) { best = i; bestTarget = target; }
            }
            return best;
        }
        public float IdleSeconds => idle;
        public bool BoosterPointerVisible => boosterPointer != null;
        void OnBoosterIntroduced(int booster) { boosterIntro = booster; }
        void UpdateBoosterPointer()
        {
            // Partner 26/11: the hand waits until the booster can really be used (Undo needs a finished move first).
            var pending = boosterIntro >= 0 ? ui.BoosterButton(boosterIntro) : null;
            if (boosterIntro >= 0 && boosterPointer == null && !ui.HasModal && (pending == null || pending.interactable && !controller.IsAnimating))
            {
                var button = pending; boosterIntro = -1;
                if (button != null && ui.theme != null && ui.theme.tutorialHand != null)
                {
                    boosterPointer = UIFactory.Rect("Booster unlock pointer", ui.effects.parent, new Vector2(1080, 1920), Vector2.zero);
                    var group = boosterPointer.gameObject.AddComponent<CanvasGroup>(); group.blocksRaycasts = false; group.interactable = false;
                    TutorialDialogStyle.DrawOnTop(boosterPointer.gameObject, false);
                    var hand = UIFactory.Panel("Hand", boosterPointer, Vector2.one * 180, Vector2.zero, Color.white, ui.theme.tutorialHand);
                    hand.preserveAspect = true; hand.raycastTarget = false;
                    boosterTarget = (RectTransform)button.transform; boosterPointerStarted = Time.unscaledTime;
                }
            }
            if (boosterPointer == null) return;
            if (Time.unscaledTime - boosterPointerStarted > 3.5f || ui.HasModal || boosterTarget == null)
            { Destroy(boosterPointer.gameObject); boosterPointer = null; return; }
            var tip = (RectTransform)boosterPointer.GetChild(0);
            Vector2 at = boosterPointer.InverseTransformPoint(boosterTarget.position);
            tip.anchoredPosition = at + new Vector2(50, -57) + new Vector2(0, Mathf.Abs(Mathf.Sin((Time.unscaledTime - boosterPointerStarted) * 5)) * 22);
        }
        void OnPeelCompleted(int index) { firstPeelDone = true; pendingTap = -1; HideHint(); }
        // Hint booster: the hand keeps demonstrating the drag-from-edge on the chosen sticker until the player starts a drag.
        void OnHintBooster(int index)
        {
            if (controller == null) return;
            session = controller.Session; pendingTap = -1;
            ShowHint(index, true); boosterHint = hintRoot != null;
            if (boosterHint) Toast("Peel this sticker next!", 2.2f);
        }
        void OnMessage(string message) { if (controller != null) Toast(message, 2.8f); }

        void ShowHint(int index, bool persistent)
        {
            HideHint();
            if (ui.theme == null || ui.theme.tutorialHand == null || !ui.stickerViews.ContainsKey(index)) return;
            hintIndex = index; hintPersistent = persistent; hintStarted = Time.unscaledTime;
            boosterHint = false;
            hintRoot = UIFactory.Rect(persistent ? "Holding area pointer" : "Recurring drag guide", ui.effects.parent, new Vector2(1080, 1920), Vector2.zero);
            hintRoot.SetAsLastSibling();
            var group = hintRoot.gameObject.AddComponent<CanvasGroup>(); group.blocksRaycasts = false; group.interactable = false;
            trail.Clear();
            for (int i = 0; i < 5; i++)
            {
                var dot = UIFactory.Panel("Trail " + i, hintRoot, Vector2.one * (26 - i * 3), Vector2.zero, new Color(1, 1, 1, .0f), ui.theme.roundedPanel != null ? ui.theme.roundedPanel : ui.panelSprite);
                dot.raycastTarget = false; trail.Add(dot);
            }
            var pointer = UIFactory.Panel("Hand", hintRoot, Vector2.one * 180, Vector2.zero, Color.white, ui.theme.tutorialHand);
            pointer.preserveAspect = true; pointer.raycastTarget = false; hintHand = pointer.rectTransform;
            AnimateHint();
        }
        void AnimateHint()
        {
            Vector2 edge, direction;
            BoardGeometry.TryEdgePoint(session, hintIndex, controller.balance.peelEdgeBand, out edge, out direction);
            Vector2 start = hintRoot.InverseTransformPoint(ui.board.TransformPoint(edge));
            // The demonstration grabs the edge and drags across the sticker, towards its centre.
            hintOutward = -((Vector2)hintRoot.InverseTransformVector(ui.board.TransformVector(direction))).normalized;
            float t = Time.unscaledTime - hintStarted;
            float f = Mathf.Clamp01((t % 1.6f - .25f) / .9f), travel = Mathf.SmoothStep(0, 1, f) * 170;
            hintHand.anchoredPosition = start + new Vector2(50, -57) + hintOutward * travel;
            hintHand.localScale = Vector3.one * (1 - Mathf.Sin(f * Mathf.PI) * .08f);
            for (int i = 0; i < trail.Count; i++)
            {
                float back = travel - i * 28;
                trail[i].rectTransform.anchoredPosition = start + hintOutward * Mathf.Max(0, back);
                trail[i].color = new Color(1, 1, 1, back > 0 && f < 1 ? .55f * (1 - i / (float)trail.Count) : 0);
            }
        }
        void HideHint()
        {
            if (hintRoot != null) { hintRoot.gameObject.SetActive(false); Destroy(hintRoot.gameObject); }
            hintRoot = hintHand = null; trail.Clear(); hintIndex = -1; hintPersistent = false; boosterHint = false;
        }

        // Step 4: point at a peelable sticker whose sheet is not on screen, so its trip to the holding area can be shown.
        void PointAtHoldingCandidate()
        {
            if (session.Buffer.Count >= session.Capacity - 1) return;
            for (int i = 0; i < session.Stickers.Count; i++)
                if (session.Stickers[i].location == StickerLocation.Board && session.Legal(i) && !session.HasTarget(i))
                {
                    ShowHint(i, true);
                    Toast(TutorialDialogStyle.Ready(ui.theme) ? "No sheet for this one yet?\nPeel it anyway.\nIt waits in the holding area." : "No sheet for this one yet? Peel it anyway.\nIt waits in the holding area.", 6);
                    return;
                }
        }

        // ---------- level-1 tips ----------
        void OnEvent(PuzzleEvent e)
        {
            if (!LevelOne || save == null) return;
            switch (e.kind)
            {
                case PuzzleEventKind.Buffered:
                    waited.Add(e.sticker);
                    if (!Done(TutorialLesson.Holding))
                    {
                        Complete(TutorialLesson.Holding); if (hintPersistent) HideHint();
                        if (toastGroup != null) { toastUntil = 0; toastGroup.alpha = 0; }   // replace the pointer tip immediately
                        Toast("Stickers without a sheet wait here.\nIf all 4 holding slots fill up, you lose!", 3.4f);
                    }
                    break;
                case PuzzleEventKind.Collected:
                    if (waited.Remove(e.sticker))
                    {
                        if (!Done(TutorialLesson.HoldingCollect)) { Complete(TutorialLesson.HoldingCollect); Toast("Its sheet appeared, so the waiting\nsticker jumped in automatically!", 3.2f); }
                    }
                    else if (!Done(TutorialLesson.AutoMove)) { Complete(TutorialLesson.AutoMove); Toast("Peeled stickers fly to their\nmatching sheet automatically!", 2.8f); }
                    break;
                case PuzzleEventKind.CategoryCompleted:
                    if (!Done(TutorialLesson.SheetSwap)) { Complete(TutorialLesson.SheetSwap); Toast("4 matching stickers complete a sheet.\nA new sheet slides in!", 3.2f); }
                    break;
            }
        }
        void Complete(TutorialLesson lesson) { save.CompleteTutorial(lesson); }

        void Toast(string message, float seconds)
        {
            if (toastRoot != null && Time.unscaledTime < toastUntil && toastText.text != message) { queued.Enqueue(new KeyValuePair<string, float>(message, seconds)); return; }
            Show(message, seconds);
        }
        void Show(string message, float seconds)
        {
            bool partner = TutorialDialogStyle.Ready(ui.theme);
            if (toastRoot == null && partner)
            {
                // Partner Tutorial Dialog v01 "Simple": shared navy 9-slice panel, top edge fixed, grows down per extra line.
                toastRoot = TutorialDialogStyle.Simple(ui.effects.parent, ui.theme, out toastText);
                toastGroup = toastRoot.gameObject.AddComponent<CanvasGroup>(); toastGroup.blocksRaycasts = false; toastGroup.alpha = 0;
            }
            if (toastRoot == null)
            {
                toastRoot = UIFactory.Rect("Tutorial tip", ui.effects.parent, new Vector2(900, 150), Vector2.zero);
                toastGroup = toastRoot.gameObject.AddComponent<CanvasGroup>(); toastGroup.blocksRaycasts = false; toastGroup.alpha = 0;
                var sprite = ui.theme != null ? ui.theme.roundedPanel : ui.panelSprite;
                var rim = UIFactory.Panel("Tip rim", toastRoot, new Vector2(900, 150), Vector2.zero, new Color(.96f, .74f, .28f, 1), sprite); rim.raycastTarget = false;
                var card = UIFactory.Panel("Tip card", rim.transform, new Vector2(890, 140), Vector2.zero, new Color(.08f, .12f, .23f, .96f), sprite); card.raycastTarget = false;
                toastText = UIFactory.Text("Tip text", card.transform, "", 34, new Vector2(840, 130), Vector2.zero, Color.white);
                toastText.alignment = TextAlignmentOptions.Center; toastText.fontStyle = FontStyles.Bold;
                if (ui.theme != null) ui.theme.ApplyTextStyle(toastText);
                if (ui.theme != null && ui.theme.Nunito) ui.theme.Type(toastText, false, 34, Color.white, 24, wrap: true);
                if (ui.theme != null && ui.theme.HasSkin) { UISkin.Apply(rim, ui.theme.outlinePanel, new Color(.11f, .15f, .27f, .97f)); card.enabled = false; }
            }
            toastRoot.SetAsLastSibling();
            toastText.text = message; toastUntil = Time.unscaledTime + seconds;
            if (partner) TutorialDialogStyle.Fit(toastRoot, toastText);
            ui.board.GetWorldCorners(corners);
            float top = toastRoot.parent.InverseTransformPoint(corners[1]).y;
            // Legacy card is centred 95 below the board top (its top edge 20 below); the partner face keeps that top edge.
            toastRoot.anchoredPosition = new Vector2(0, partner ? top - 20 : top - 95);   // just inside the top of the board, below sheets and holding area
        }
    }
}
