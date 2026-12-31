import { useLayoutEffect, useRef, useState, type CSSProperties } from 'react';

// Banner at the top of the page.
//
// To add the header photo, drop a black & white (or any) image at
// frontend/public/header.jpg — it's shown in grayscale automatically.
// Use a different file name by changing HEADER_IMAGE below.
const HEADER_IMAGE = "/header.jpg";

const TITLE = "LEONS QUEER CALENDAR";

// How fast a tagline too long for the screen scrolls by (pixels per second): slow enough to read.
const SCROLL_SPEED = 35;

/** tagline: the line under the title (null while it loads: the banner keeps its height). */
export function Hero({ tagline }: { tagline: string | null }) {
  // A tagline that doesn't fit on one line scrolls slowly from right to left, like a ticker (two copies, so it loops
  // without a gap); one that fits stays still and centered. Measured again when the tagline or the screen width changes.
  const boxRef = useRef<HTMLParagraphElement>(null);
  const textRef = useRef<HTMLSpanElement>(null);
  const [scrollSeconds, setScrollSeconds] = useState<number | null>(null);

  useLayoutEffect(() => {
    const box = boxRef.current;
    const text = textRef.current;
    if (!box || !text) return;
    const measure = () => {
      const style = getComputedStyle(box);
      const room = box.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
      const width = text.getBoundingClientRect().width;
      const gap = parseFloat(style.fontSize) * 4; // the 4em between the two copies (see .tagline-track)
      setScrollSeconds(width > room + 1 ? (width + gap) / SCROLL_SPEED : null);
    };
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(box);
    return () => observer.disconnect();
  }, [tagline]);

  const text = tagline ?? '\u00a0';
  return (
    <section aria-label="Leons Queer Calendar">
      <div className="hero">
        <div className="hero-photo" style={{ backgroundImage: `url(${HEADER_IMAGE})` }} />
        <div className="hero-halftone" />
        <div className="hero-vignette" />

        <div className="hero-inner">
          <h1 className="marquee-title">
            {TITLE.split(' ').map((word, i) => (
              <span key={word}>
                {i > 0 && ' '}
                <span className="marquee-word">{word}</span>
              </span>
            ))}
          </h1>
        </div>
      </div>

      <p ref={boxRef} className={`hero-tagline ${scrollSeconds ? 'is-scrolling' : ''}`}>
        <span
          className="tagline-track"
          style={scrollSeconds ? ({ '--tagline-seconds': `${scrollSeconds}s` } as CSSProperties) : undefined}
        >
          <span ref={textRef}>{text}</span>
          {scrollSeconds && <span aria-hidden="true">{text}</span>}
        </span>
      </p>
    </section>
  );
}
