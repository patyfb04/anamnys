import { useCallback, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { toast } from "@anamnys/shared/ui/Toaster";
import { formatMarkTime } from "@anamnys/shared/lib/markTime";
import type { MarkResult } from "@/hooks/useLiveRecorder";

export const MAX_MARKS = 50;
const LABEL_WINDOW_MS = 10_000;

// The label field shown for a few seconds after a mark (the mark is held by the server until the recording ends).
export interface PendingLabel {
  markId: string;
  atMs: number;
}

interface Options {
  // A session recording is capturing now ("recording"): the button and the shortcut work.
  enabled: boolean;
  // A session recording is in progress (recording or paused): the count and the label field are kept.
  active: boolean;
  mark: (label?: string | null) => Promise<MarkResult>;
  relabelMark: (markId: string, label: string | null) => Promise<MarkResult>;
}

export interface MarkMoment {
  enabled: boolean;
  limitReached: boolean;
  busy: boolean;
  failed: boolean;
  pendingLabel: PendingLabel | null;
  markNow: () => void;
  saveLabel: (label: string) => Promise<boolean>;
  dismissLabel: () => void;
  // What is typed in the open label field (kept so Stop can save it before the recording is finalized).
  setDraft: (value: string) => void;
  // Saves a non-empty typed label through relabelMark; call before stopping while the server still holds the marks.
  flushLabel: () => Promise<void>;
  // The label field has focus: the 10-second window waits (restarts on blur).
  holdLabel: (held: boolean) => void;
}

// Elements that take typed text: the M shortcut must not fire while one has focus.
function isTyping(el: Element | null): boolean {
  if (!el || !(el instanceof HTMLElement)) return false;
  if (el.isContentEditable) return true;
  const tag = el.tagName;
  return tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT";
}

// "Marcar este momento" (spec 2026-11-27 §4): the button, the M shortcut, the 10-second label field and the toast.
// Nothing here logs or shows the label beyond the field itself; the toast carries only the time.
export function useMarkMoment({ enabled, active, mark, relabelMark }: Options): MarkMoment {
  const { t } = useTranslation();
  const [count, setCount] = useState(0);
  const [limitReached, setLimitReached] = useState(false);
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [pendingLabel, setPendingLabel] = useState<PendingLabel | null>(null);
  const [held, setHeld] = useState(false);
  const busyRef = useRef(false);
  const draftRef = useRef("");

  // A new recording starts from zero; the label field goes away with the recording.
  useEffect(() => {
    if (active) return;
    setCount(0);
    setLimitReached(false);
    setFailed(false);
    setPendingLabel(null);
    setHeld(false);
  }, [active]);

  // The field closes 10 s after the mark, unless the provider is typing in it.
  useEffect(() => {
    if (!pendingLabel || held) return;
    const id = setTimeout(() => setPendingLabel(null), LABEL_WINDOW_MS);
    return () => clearTimeout(id);
  }, [pendingLabel, held]);

  // The error under the button clears after a moment.
  useEffect(() => {
    if (!failed) return;
    const id = setTimeout(() => setFailed(false), 6000);
    return () => clearTimeout(id);
  }, [failed]);

  const atLimit = limitReached || count >= MAX_MARKS;

  const markNow = useCallback(() => {
    if (!enabled || atLimit || busyRef.current) return;
    busyRef.current = true;
    setBusy(true);
    setFailed(false);
    void mark(null)
      .then((r) => {
        if (r.status === "ok" && r.markId && r.atMs !== undefined) {
          setCount((c) => c + 1);
          setHeld(false);
          draftRef.current = "";
          setPendingLabel({ markId: r.markId, atMs: r.atMs });
          toast.success(t("liveSession.marks.marked", { time: formatMarkTime(r.atMs) }));
        } else if (r.status === "too_many_marks") {
          setLimitReached(true);
          toast.error(t("liveSession.marks.limit"));
        } else {
          setFailed(true);
          toast.error(t("liveSession.marks.failed"));
        }
      })
      .finally(() => {
        busyRef.current = false;
        setBusy(false);
      });
  }, [enabled, atLimit, mark, t]);

  const saveLabel = useCallback(async (label: string): Promise<boolean> => {
    const target = pendingLabel;
    if (!target) return false;
    const r = await relabelMark(target.markId, label.trim() || null);
    if (r.status === "ok") {
      setPendingLabel((p) => (p?.markId === target.markId ? null : p));
      setHeld(false);
      toast.success(t("liveSession.marks.labelSaved"));
      return true;
    }
    toast.error(t(r.status === "invalid_label" ? "liveSession.marks.invalidLabel" : "liveSession.marks.labelFailed"));
    return false;
  }, [pendingLabel, relabelMark, t]);

  const dismissLabel = useCallback(() => {
    setPendingLabel(null);
    setHeld(false);
  }, []);

  const setDraft = useCallback((value: string) => {
    draftRef.current = value;
  }, []);

  const flushLabel = useCallback(async () => {
    const target = pendingLabel;
    const draft = draftRef.current.trim();
    if (!target || !draft) return;
    try {
      const r = await relabelMark(target.markId, draft);
      if (r.status !== "ok") toast.error(t("liveSession.marks.labelFailed"));
    } catch {
      toast.error(t("liveSession.marks.labelFailed"));
    }
  }, [pendingLabel, relabelMark, t]);

  // M while recording a session: not while typing, not with a modifier, not on key repeat.
  useEffect(() => {
    if (!enabled) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "m" && e.key !== "M") return;
      if (e.repeat || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey) return;
      if (isTyping(e.target as Element | null) || isTyping(document.activeElement)) return;
      e.preventDefault();
      markNow();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [enabled, markNow]);

  return {
    enabled,
    limitReached: atLimit,
    busy,
    failed,
    pendingLabel,
    markNow,
    saveLabel,
    dismissLabel,
    setDraft,
    flushLabel,
    holdLabel: setHeld,
  };
}
