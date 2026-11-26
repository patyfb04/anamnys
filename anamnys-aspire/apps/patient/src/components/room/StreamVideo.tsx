import { useEffect, useRef, type RefObject } from "react";

// A <video> bound to a MediaStream. playsInline keeps iOS from going full screen; the local preview is muted (no echo)
// and mirrored like a mirror. An unmuted element whose play() the browser refuses (autoplay with sound without a recent
// tap) reports it through onBlocked, so the page can offer a "tap to turn the sound on" button that calls play() from
// the click (through videoRef).
export default function StreamVideo({
  stream,
  muted = false,
  mirrored = false,
  className = "",
  label,
  videoRef,
  onBlocked,
}: {
  stream: MediaStream | null;
  muted?: boolean;
  mirrored?: boolean;
  className?: string;
  label: string;
  videoRef?: RefObject<HTMLVideoElement | null>;
  onBlocked?: () => void;
}) {
  const ownRef = useRef<HTMLVideoElement>(null);
  const ref = videoRef ?? ownRef;
  const blockedRef = useRef(onBlocked);

  useEffect(() => {
    blockedRef.current = onBlocked;
  }, [onBlocked]);

  useEffect(() => {
    const video = ref.current;
    if (!video) return;
    if (video.srcObject !== stream) video.srcObject = stream;
    if (!stream) return;
    video.play().catch((e: unknown) => {
      if (!muted && (e as { name?: string } | null)?.name === "NotAllowedError") blockedRef.current?.();
    });
  }, [stream, muted, ref]);

  return (
    <video
      ref={ref}
      aria-label={label}
      autoPlay
      playsInline
      muted={muted}
      className={`${mirrored ? "-scale-x-100" : ""} ${className}`}
    />
  );
}
