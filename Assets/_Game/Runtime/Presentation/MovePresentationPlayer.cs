using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
namespace StickyPeerSort
{
    // Unity animation adapter. Logical gameplay only sees IMovePresenter.
    public sealed class MovePresentationPlayer : IMovePresenter, IUndoPresenter
    {
        readonly GameplayUI ui;
        readonly IGameplayReadModel context;
        readonly ICoroutineRunner runner;
        int activePresentations, issuedMove, nextCommit;
        bool transitionPending;
        readonly HashSet<int> heldStickers = new HashSet<int>();
        public bool HoldsSticker(int index) { return heldStickers.Contains(index); }
        public bool IsBusy { get; private set; }
        public bool BlocksInput => transitionPending;
        public PuzzleEventKind? Phase { get; private set; }
        public IGameFeedback Feedback { get; set; } = new SilentFeedback();
        public event Action<PuzzleEvent> EventFinished;
        public event Action Drained;
        public MovePresentationPlayer(GameplayUI ui, IGameplayReadModel context, ICoroutineRunner runner)
        { this.ui = ui; this.context = context; this.runner = runner; }
        public void Reset()
        {
            runner.CancelAll(); activePresentations = issuedMove = nextCommit = undoFlights = 0;
            IsBusy = transitionPending = false; Phase = null; heldStickers.Clear(); if (ui != null && ui.effects != null) UIFactory.Clear(ui.effects);
            if (ui != null) ui.Celebration?.ResetEffects();
        }
        public void Enqueue(MovePresentation move)
        {
            transitionPending |= move.BlocksInput; int ticket = issuedMove++;
            foreach (var e in move.Events) if (e.kind == PuzzleEventKind.Unlocked || e.kind == PuzzleEventKind.Revealed) heldStickers.Add(e.sticker);
            activePresentations++; IsBusy = true; runner.Run(Present(move.Events, move.Snapshot, ticket));
        }
        IEnumerator Present(IReadOnlyList<PuzzleEvent> events, GameSession resolved, int ticket)
        {
            IsBusy = true;
            var specials = new SpecialStickerPresentation(ui, context, Feedback);
            var animatedUnlocks = new HashSet<int>();
            foreach (var e in events)
            {
                Phase = e.kind;
                bool landing = e.kind == PuzzleEventKind.Collected || e.kind == PuzzleEventKind.Buffered;
                bool timedFeedback = e.kind == PuzzleEventKind.CategoryCompleted || e.kind == PuzzleEventKind.Unlocked || e.kind == PuzzleEventKind.Revealed;
                if (!landing && !timedFeedback) Feedback.Play(e.kind);
                // Short amplitude pulses (GameHaptics) instead of Handheld.Vibrate's long buzz; the peel pulse comes from the drag (PeelFeedback).
                if (context.Balance.haptics && e.kind == PuzzleEventKind.CategoryCompleted) GameHaptics.Pulse(30, 200, true);
                StickerView view;
                // Each flight owns its peel/stick sequence; other ordinary taps can start concurrently.
                if (e.kind == PuzzleEventKind.Collected || e.kind == PuzzleEventKind.Buffered)
                {
                    // Use the visible card and actual target slot, never the final logical category list.
                    var target = ui.Destination(e);
                    bool fromBoard = ui.stickerViews.TryGetValue(e.sticker, out view);
                    var backing = fromBoard && view.DragPeel != null ? view.DragPeel.TakeBackingPaper() : null;
                    if (fromBoard && backing == null) backing = StickerBackingPaper.Create(view, ui, context.Balance, e.sticker);
                    if (backing != null) backing.SetPeel(1);
                    float rotation = fromBoard ? Mathf.DeltaAngle(ui.effects.eulerAngles.z, view.Rect.eulerAngles.z) : 0;
                    if (rotation > 180) rotation -= 360;
                    Vector3 start; Vector2 size;
                    float peeledAmount, peelDirection;
                    if (!ui.TakeSticker(e.sticker, out start, out size, out peeledAmount, out peelDirection))
                        throw new System.InvalidOperationException("Missing visible source for sticker " + e.sticker);
                    var d = resolved.Stickers[e.sticker].placement.definition;
                    var ghost = UIFactory.Panel("Flying sticker " + e.sticker, ui.effects, size, Vector2.zero, d.tint, d.ArtworkSprite);
                    StickerVisuals.Apply(ghost, d);
                    StickerPeelLayer.Prepare(ghost, ui);
                    ghost.transform.position = start;
                    ghost.rectTransform.localRotation = Quaternion.Euler(0, 0, rotation);
                    var text = d.showLabel ? UIFactory.Text("Label", ghost.transform, d.displayName, 25, size * .9f, Vector2.zero) : null;
                    var page = new StickerPeelPresentation(ghost, text, context.Balance, d);
                    page.DirectionDegrees = peelDirection;
                    // Curl the original sprite mesh before adding the cosmetic shadow mesh.
                    UnityEngine.UI.Shadow flightShadow = null;
                    if (ui.theme != null && ui.theme.referenceComposition)
                    {
                        flightShadow = ghost.gameObject.AddComponent<UnityEngine.UI.Shadow>();
                        flightShadow.effectColor = new Color(.2f, .1f, .03f, .25f);
                        flightShadow.effectDistance = new Vector2(4, -7);
                    }
                    if (peeledAmount < .999f) yield return page.Animate(peeledAmount, 1, context.Balance.peelDuration);
                    else page.Set(1); // Continue the user's completed peel; never restart it at zero.
                    if (backing != null) backing.Release();
                    Vector2 targetSize = target.sizeDelta;
                    if (e.kind == PuzzleEventKind.Buffered) targetSize -= new Vector2(10, 19);
                    Vector3 end = target.position; float t = 0;
                    while (t < context.Balance.travelDuration)
                    {
                        end = target.position;
                        targetSize = target.sizeDelta - (e.kind == PuzzleEventKind.Buffered ? new Vector2(10, 19) : Vector2.zero);
                        t += Time.unscaledDeltaTime; float f = context.Balance.easing.Evaluate(Mathf.Clamp01(t / Mathf.Max(.001f, context.Balance.travelDuration)));
                        ghost.transform.position = Vector3.Lerp(start, end, f) + ui.effects.up * Mathf.Sin(f * Mathf.PI) * context.Balance.flightArc;
                        ghost.rectTransform.sizeDelta = Vector2.Lerp(size, targetSize, f);
                        float press = Mathf.Clamp01(t / Mathf.Max(.001f, Mathf.Min(context.Balance.pressDuration, context.Balance.travelDuration * .3f)));
                        float peel = Mathf.Clamp01(t / Mathf.Max(.001f, context.Balance.pressDuration + context.Balance.peelDuration));
                        ghost.transform.localScale = Vector3.one * (1 - Mathf.Sin(press * Mathf.PI) * .06f + Mathf.Sin(peel * Mathf.PI) * context.Balance.flightPop);
                        ghost.rectTransform.localRotation = Quaternion.Euler(0, 0, Mathf.Lerp(rotation, 0, f));
                        if (flightShadow != null) flightShadow.effectDistance = new Vector2(4, -7 - Mathf.Sin(f * Mathf.PI) * 10);
                        if (text != null) text.rectTransform.sizeDelta = ghost.rectTransform.sizeDelta * .9f;
                        yield return null;
                    }
                    ghost.transform.position = target.position;
                    ghost.transform.localScale = Vector3.one;
                    ghost.rectTransform.sizeDelta = targetSize;
                    ghost.rectTransform.localRotation = Quaternion.identity;
                    // Flights may overlap, but commits and card transitions keep the logical move order.
                    while (ticket != nextCommit)
                    {
                        ghost.transform.position = target.position;
                        ghost.rectTransform.sizeDelta = target.sizeDelta - (e.kind == PuzzleEventKind.Buffered ? new Vector2(10, 19) : Vector2.zero);
                        yield return null;
                    }
                    ghost.transform.position = target.position;
                    ghost.rectTransform.sizeDelta = target.sizeDelta - (e.kind == PuzzleEventKind.Buffered ? new Vector2(10, 19) : Vector2.zero);
                    // Reverse the same fold onto the live destination; commit/count/SFX follow the final flattening.
                    yield return page.Animate(1, 0, context.Balance.stickDuration, () =>
                    {
                        ghost.transform.position = target.position;
                        ghost.rectTransform.sizeDelta = target.sizeDelta - (e.kind == PuzzleEventKind.Buffered ? new Vector2(10, 19) : Vector2.zero);
                        if (flightShadow != null) flightShadow.effectDistance = new Vector2(4, -7);
                        if (text != null) text.rectTransform.sizeDelta = ghost.rectTransform.sizeDelta * .9f;
                    });
                    ui.Land(e, resolved);
                    Feedback.Play(e.kind);
                    runner.Run(LandBounce(target));   // game feel: the receiving slot pops so the landing reads as a hit
                    if (context.Balance.haptics) GameHaptics.Pulse(10, e.kind == PuzzleEventKind.Collected ? 90 : 60);
                    if (context.Balance.celebrations) ui.Celebration?.Land(target);
                    ghost.gameObject.SetActive(false); UnityEngine.Object.Destroy(ghost.gameObject);
                    ui.UpdateTrayStatus(ui.waitingViews.Count, resolved.Capacity);
                    yield return null; // Render the landed sticker for at least one frame.
                }
                if (e.kind == PuzzleEventKind.CategoryCompleted)
                {
                    var card = ui.categoryViews[e.category];
                    ui.SetInstruction(resolved.Categories[e.category].objective.category.title + " collection complete!");
                    float hold = 0;
                    while (hold < context.Balance.categoryFilledHold) { hold += Time.unscaledDeltaTime; yield return null; }
                    Feedback.Play(e.kind);
                    if (context.Balance.celebrations) ui.Celebration?.Collection(card.rect);
                    yield return Scale(card.rect, 1.06f, context.Balance.categoryDuration * .5f);
                    yield return Scale(card.rect, 1, context.Balance.categoryDuration * .5f);
                    // A key must leave the filled card before that card exits or its replacement enters.
                    foreach (var unlock in events)
                    {
                        if (unlock.kind != PuzzleEventKind.Unlocked || animatedUnlocks.Contains(unlock.sticker)) continue;
                        var config = resolved.Stickers[unlock.sticker].placement.special;
                        if (config.unlockCondition != UnlockCondition.CategoryCompleted || config.dependencyId != resolved.Categories[e.category].objective.category.id) continue;
                        yield return specials.Unlock(unlock.sticker, card.rect.Find("Unlock key") as RectTransform);
                        animatedUnlocks.Add(unlock.sticker);
                    }
                    yield return TransitionCard(card, false);
                    ui.RemoveCategory(e.category);
                }
                if (e.kind == PuzzleEventKind.CategoryActivated)
                {
                    var card = ui.ActivateCategory(e.category, resolved);
                    yield return TransitionCard(card, true);
                }
                if (e.kind == PuzzleEventKind.IceBroken) ui.RefreshSticker(e.sticker);
                if (e.kind == PuzzleEventKind.Unlocked && !animatedUnlocks.Contains(e.sticker)) yield return specials.Unlock(e.sticker, null);
                if (e.kind == PuzzleEventKind.Revealed) yield return specials.Reveal(e.sticker);
                if (e.kind == PuzzleEventKind.Win && context.Balance.celebrations)
                    ui.Celebration?.Win(context.Progress.highestCompleted < resolved.Level.levelNumber ? resolved.Level.coinReward : 0);
                if (e.kind == PuzzleEventKind.Fail)
                {
                    ui.SetInstruction("Waiting tray full! Undo or retry with a different order.");
                    if (context.Balance.celebrations) ui.Celebration?.Land(ui.buffer, false);
                    yield return new WaitForSecondsRealtime(.24f); // Let the final occupied slot show before the lose modal.
                }
                if (e.kind == PuzzleEventKind.Unlocked || e.kind == PuzzleEventKind.Revealed) heldStickers.Remove(e.sticker);
                EventFinished?.Invoke(e);
            }
            while (ticket != nextCommit) yield return null;
            nextCommit++; activePresentations--;
            if (activePresentations > 0) yield break;
            Phase = null; IsBusy = false; transitionPending = false; heldStickers.Clear();
            Drained?.Invoke();
        }
        // ---------- Undo return flight (partner 26/11, round 4) ----------
        sealed class UndoSource { public Vector3 position; public Vector2 size; public bool known; public int category = -1, slot = -1; }
        public object CaptureUndo(GameSession before)
        {
            var sources = new Dictionary<int, UndoSource>();
            if (ui == null || before == null) return sources;
            for (int i = 0; i < before.Stickers.Count; i++)
            {
                if (before.Stickers[i].location == StickerLocation.Board) continue;
                var source = new UndoSource(); UnityEngine.UI.Image waiting;
                if (ui.waitingViews.TryGetValue(i, out waiting) && waiting != null)
                { source.position = waiting.transform.position; source.size = waiting.rectTransform.sizeDelta; source.known = true; }
                for (int c = 0; c < before.Categories.Count && source.category < 0; c++)
                {
                    var targets = before.Categories[c].targets;
                    for (int s = 0; s < targets.Length; s++) if (targets[s] == i) { source.category = c; source.slot = s; break; }
                }
                if (!source.known && source.category >= 0) source.known = SlotOf(source.category, source.slot, out source.position, out source.size);
                sources[i] = source;
            }
            return sources;
        }
        public void PlayUndo(object capture, GameSession after)
        {
            var sources = capture as Dictionary<int, UndoSource>;
            if (sources == null || ui == null || ui.effects == null || after == null) return;
            var returning = new List<int>();
            foreach (var pair in sources)
            {
                if (pair.Key >= after.Stickers.Count || after.Stickers[pair.Key].location != StickerLocation.Board || !ui.stickerViews.ContainsKey(pair.Key)) continue;
                var source = pair.Value;
                // A sheet that was completed and left the screen comes back with the rewind: start from its restored slot.
                if (!source.known && source.category >= 0) source.known = SlotOf(source.category, source.slot, out source.position, out source.size);
                if (source.known) returning.Add(pair.Key);
            }
            if (returning.Count == 0) return;
            undoFlights++; IsBusy = true; transitionPending = true;
            foreach (int i in returning) heldStickers.Add(i);
            runner.Run(ReturnToBoard(returning, sources, after));
        }
        int undoFlights;
        public bool UndoFlying => undoFlights > 0;
        bool SlotOf(int category, int slot, out Vector3 position, out Vector2 size)
        {
            position = Vector3.zero; size = Vector2.zero; CategoryCardPresentation card;
            if (!ui.categoryViews.TryGetValue(category, out card) || card == null || card.targets == null || slot < 0 || slot >= card.targets.Length || card.targets[slot] == null) return false;
            var rect = card.targets[slot].rectTransform; position = rect.position; size = StickerPeelLayer.SizeInOverlay(rect, ui.effects); return true;
        }
        IEnumerator ReturnToBoard(List<int> stickers, Dictionary<int, UndoSource> sources, GameSession after)
        {
            var views = new List<StickerView>(); var ghosts = new List<UnityEngine.UI.Image>(); var labels = new List<RectTransform>();
            var groups = new List<CanvasGroup>(); var addedGroups = new List<bool>(); var alphas = new List<float>();
            foreach (int i in stickers)
            {
                StickerView view; if (!ui.stickerViews.TryGetValue(i, out view) || view == null) continue;
                var d = after.Stickers[i].placement.definition; var source = sources[i];
                var ghost = UIFactory.Panel("Undo sticker " + i, ui.effects, source.size, Vector2.zero, d.tint, d.ArtworkSprite);
                StickerVisuals.Apply(ghost, d); ghost.raycastTarget = false; ghost.transform.position = source.position;
                var text = d.showLabel ? UIFactory.Text("Label", ghost.transform, d.displayName, 25, source.size * .9f, Vector2.zero) : null;
                // The real board sticker stays hidden until the flying copy reaches it.
                var group = view.GetComponent<CanvasGroup>(); bool added = group == null; if (added) group = view.gameObject.AddComponent<CanvasGroup>();
                views.Add(view); ghosts.Add(ghost); labels.Add(text != null ? text.rectTransform : null);
                groups.Add(group); addedGroups.Add(added); alphas.Add(group.alpha); group.alpha = 0;
            }
            // Slightly slower than a forward flight (0.24 s) so the player can follow which move was taken back.
            float duration = Mathf.Max(.32f, context.Balance.travelDuration), t = 0;
            var starts = new List<Vector3>(); var startSizes = new List<Vector2>();
            foreach (var g in ghosts) { starts.Add(g.transform.position); startSizes.Add(g.rectTransform.sizeDelta); }
            while (t < duration)
            {
                // The rewind re-renders the board, so its first frame is long: cap the step so the flight does not skip ahead.
                t += Mathf.Min(Time.unscaledDeltaTime, 1 / 30f); float f = context.Balance.easing.Evaluate(Mathf.Clamp01(t / duration));
                for (int k = 0; k < ghosts.Count; k++)
                {
                    if (views[k] == null || ghosts[k] == null) continue;
                    Vector3 end = views[k].transform.position; Vector2 endSize = StickerPeelLayer.SizeInOverlay(views[k].Rect, ui.effects);
                    float rotation = Mathf.DeltaAngle(ui.effects.eulerAngles.z, views[k].Rect.eulerAngles.z);
                    ghosts[k].transform.position = Vector3.Lerp(starts[k], end, f) + ui.effects.up * Mathf.Sin(f * Mathf.PI) * context.Balance.flightArc;
                    ghosts[k].rectTransform.sizeDelta = Vector2.Lerp(startSizes[k], endSize, f);
                    ghosts[k].rectTransform.localRotation = Quaternion.Euler(0, 0, Mathf.Lerp(0, rotation, f));
                    ghosts[k].transform.localScale = Vector3.one * (1 + Mathf.Sin(f * Mathf.PI) * context.Balance.flightPop);
                    if (labels[k] != null) labels[k].sizeDelta = ghosts[k].rectTransform.sizeDelta * .9f;
                }
                yield return null;
            }
            for (int k = 0; k < ghosts.Count; k++)
            {
                if (ghosts[k] != null) { ghosts[k].gameObject.SetActive(false); UnityEngine.Object.Destroy(ghosts[k].gameObject); }
                if (groups[k] != null) { if (addedGroups[k]) UnityEngine.Object.Destroy(groups[k]); else groups[k].alpha = alphas[k]; }
                if (views[k] != null) runner.Run(SettleBounce(views[k].transform));
            }
            if (ghosts.Count > 0) Feedback.Play(PuzzleEventKind.Buffered);
            foreach (int i in stickers) heldStickers.Remove(i);
            undoFlights--;
            if (undoFlights == 0 && activePresentations == 0) { IsBusy = false; transitionPending = false; Phase = null; }
        }
        // Soft landing pop relative to the sticker's own scale (board stickers are not always at scale 1).
        static IEnumerator SettleBounce(Transform target)
        {
            const float duration = .18f; float t = 0; Vector3 home = target.localScale;
            while (t < duration && target != null)
            {
                t += Time.unscaledDeltaTime; float k = Mathf.Clamp01(t / duration);
                target.localScale = home * (1 + .08f * Mathf.Sin(k * Mathf.PI));
                yield return null;
            }
            if (target != null) target.localScale = home;
        }
        IEnumerator TransitionCard(CategoryCardPresentation card, bool entering)
        {
            Vector2 home = card.rect.anchoredPosition;
            Vector2 from = entering ? home + new Vector2(0, -90) : home;
            Vector2 to = entering ? home : home + new Vector2(0, 150);
            float duration = entering ? context.Balance.categoryEnterDuration : context.Balance.categoryExitDuration;
            float t = 0;
            card.rect.anchoredPosition = from; card.rect.localScale = Vector3.one * (entering ? .8f : 1);
            card.group.alpha = entering ? 0 : 1;
            do
            {
                t += Time.unscaledDeltaTime; float f = context.Balance.easing.Evaluate(Mathf.Clamp01(t / Mathf.Max(.001f, duration)));
                card.rect.anchoredPosition = Vector2.Lerp(from, to, f);
                card.rect.localScale = Vector3.one * Mathf.Lerp(entering ? .8f : 1, entering ? 1 : .85f, f);
                card.group.alpha = entering ? f : 1 - f;
                yield return null;
            } while (t < duration);
            card.rect.anchoredPosition = to; card.rect.localScale = Vector3.one * (entering ? 1 : .85f); card.group.alpha = entering ? 1 : 0;
        }
        static IEnumerator LandBounce(Transform target)
        {
            const float duration = .22f; float t = 0;
            while (t < duration && target != null)
            {
                t += Time.unscaledDeltaTime; float k = Mathf.Clamp01(t / duration);
                target.localScale = Vector3.one * (1 + .18f * Mathf.Sin(k * Mathf.PI) * (1 - k * .5f));
                yield return null;
            }
            if (target != null) target.localScale = Vector3.one;
        }
        IEnumerator Scale(Transform target, float factor, float duration)
        {
            Vector3 start = target.localScale, end = Vector3.one * factor; float t = 0;
            while (t < duration) { t += Time.unscaledDeltaTime; target.localScale = Vector3.Lerp(start, end, Mathf.Clamp01(t / Mathf.Max(.001f, duration))); yield return null; }
            target.localScale = end;
        }
    }
}
