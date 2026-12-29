'use client'
import { useEffect, useRef, useState } from 'react'

/** The real app header on six festivals. Plays only while on screen, can be paused, and stays still for people who prefer less motion. */
export function FestivalFilm() {
  const ref = useRef<HTMLVideoElement>(null)
  const stopped = useRef(false)
  const [playing, setPlaying] = useState(false)
  useEffect(() => {
    const v = ref.current
    if (!v) return
    stopped.current = matchMedia('(prefers-reduced-motion: reduce)').matches
    const io = new IntersectionObserver(([e]) => { if (e.isIntersecting && !stopped.current) v.play().catch(() => {}); else v.pause() }, { threshold: 0.25 })
    io.observe(v)
    return () => io.disconnect()
  }, [])
  const toggle = () => {
    const v = ref.current
    if (!v) return
    stopped.current = !v.paused
    if (v.paused) v.play().catch(() => {}); else v.pause()
  }
  return (
    <>
      <video ref={ref} src="/screens/festivals.mp4" poster="/screens/festivals-poster.webp" width={1280} height={800} muted loop playsInline preload="none"
        onPlay={() => setPlaying(true)} onPause={() => setPlaying(false)}
        aria-label="The home screen changing for Christmas, Diwali, Onam, Pongal, Holi and Eid, each with its own animated scene" />
      <button type="button" className="film-toggle" onClick={toggle} aria-label={playing ? 'Pause the festival film' : 'Play the festival film'}>
        <svg width="14" height="14" viewBox="0 0 10 10" fill="currentColor" aria-hidden="true">{playing ? <path d="M1.5 0.5h2.4v9H1.5zM6.1 0.5h2.4v9H6.1z" /> : <path d="M2 0.5 9 5 2 9.5Z" />}</svg>
      </button>
    </>
  )
}
