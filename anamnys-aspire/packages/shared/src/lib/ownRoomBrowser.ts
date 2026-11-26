// Own room: browser detection, support check and the choice of permission-help text
// (design/specs/2026-11-21-own-room-call-design.md §1 "Pre-join check", §4). Pure and framework-free (no React, no DOM
// access except in readRoomCapabilities), shared by the patient and provider apps. Nothing here is logged.

// The browsers the help text knows. Every browser on iOS is WebKit underneath, so all of them get the iOS text.
export type RoomBrowser = "chrome" | "edge" | "safari_ios" | "android_chrome" | "firefox" | "safari_mac" | "other";

// The help topics with their own copy (ownRoom.permissionHelp.<topic>); the rest fall back to "generic".
export type PermissionHelpTopic = "chrome" | "edge" | "safari_ios" | "android_chrome" | "generic";

export interface BrowserHints {
  // navigator.maxTouchPoints: iPadOS reports a desktop Mac user agent and is told apart by touch.
  maxTouchPoints?: number;
}

export function detectRoomBrowser(userAgent: string, hints: BrowserHints = {}): RoomBrowser {
  const ua = userAgent || "";
  const ipadAsMac = /Macintosh/.test(ua) && (hints.maxTouchPoints ?? 0) > 1;
  if (/iPhone|iPad|iPod/.test(ua) || ipadAsMac) return "safari_ios";
  if (/Edg(e|A|iOS)?\//.test(ua)) return "edge";
  if (/Android/.test(ua)) {
    // Samsung Internet, Opera, Firefox and in-app WebViews are not Chrome; "; wv)" marks an Android WebView.
    if (/SamsungBrowser|OPR\/|Firefox\/|; wv\)/.test(ua)) return "other";
    return /Chrome\//.test(ua) ? "android_chrome" : "other";
  }
  if (/Firefox\//.test(ua)) return "firefox";
  if (/OPR\//.test(ua)) return "other";
  if (/Chrome\/|Chromium\//.test(ua)) return "chrome";
  if (/Safari\//.test(ua) && /Macintosh/.test(ua)) return "safari_mac";
  return "other";
}

export function isMobileBrowser(browser: RoomBrowser): boolean {
  return browser === "safari_ios" || browser === "android_chrome";
}

// What the browser offers for the room. secureContext: getUserMedia needs https (or localhost).
export interface RoomCapabilities {
  secureContext: boolean;
  getUserMedia: boolean;
  peerConnection: boolean;
  audioContext: boolean;
}

export type RoomMissingFeature = "secure_context" | "media_devices" | "peer_connection";

export interface RoomSupport {
  // false: the room cannot work here; show the unsupported-browser notice.
  supported: boolean;
  missing: RoomMissingFeature[];
  // No WebAudio: the mic level meter and the test tone are not shown; the call still works.
  levelMeter: boolean;
}

export function checkRoomSupport(caps: RoomCapabilities): RoomSupport {
  const missing: RoomMissingFeature[] = [];
  if (!caps.secureContext) missing.push("secure_context");
  if (!caps.getUserMedia) missing.push("media_devices");
  if (!caps.peerConnection) missing.push("peer_connection");
  return { supported: missing.length === 0, missing, levelMeter: caps.audioContext };
}

// The one impure helper: reads the capabilities from the running browser.
export function readRoomCapabilities(): RoomCapabilities {
  const w = typeof window === "undefined" ? undefined : (window as unknown as { isSecureContext?: boolean; webkitAudioContext?: unknown });
  return {
    secureContext: !!w?.isSecureContext,
    getUserMedia: typeof navigator !== "undefined" && typeof navigator.mediaDevices?.getUserMedia === "function",
    peerConnection: typeof RTCPeerConnection === "function",
    audioContext: typeof AudioContext === "function" || typeof w?.webkitAudioContext === "function",
  };
}

// The help topic for a browser, and the i18n keys of its numbered steps (ownRoom.permissionHelp.<topic>.steps.<n>).
export interface PermissionHelp {
  topic: PermissionHelpTopic;
  titleKey: string;
  stepKeys: string[];
}

const HELP_STEPS: Record<PermissionHelpTopic, number> = {
  chrome: 3,
  edge: 3,
  safari_ios: 4,
  android_chrome: 4,
  generic: 3,
};

export function permissionHelpTopic(browser: RoomBrowser): PermissionHelpTopic {
  switch (browser) {
    case "chrome":
    case "edge":
    case "safari_ios":
    case "android_chrome":
      return browser;
    default:
      return "generic";
  }
}

export function permissionHelp(browser: RoomBrowser): PermissionHelp {
  const topic = permissionHelpTopic(browser);
  const base = `ownRoom.permissionHelp.${topic}`;
  return {
    topic,
    titleKey: `${base}.title`,
    stepKeys: Array.from({ length: HELP_STEPS[topic] }, (_, i) => `${base}.steps.${i + 1}`),
  };
}

// The platform, to pick the browser recommended in the unsupported notice (ownRoom.unsupported.recommend.<platform>).
export type RoomPlatform = "ios" | "android" | "desktop";

export function detectRoomPlatform(userAgent: string, hints: BrowserHints = {}): RoomPlatform {
  if (detectRoomBrowser(userAgent, hints) === "safari_ios") return "ios";
  return /Android/.test(userAgent || "") ? "android" : "desktop";
}
