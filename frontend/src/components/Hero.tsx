// Banner at the top of the page.
//
// To add the header photo, drop a black & white (or any) image at
// frontend/public/header.jpg — it's shown in grayscale automatically.
// Use a different file name by changing HEADER_IMAGE below.
const HEADER_IMAGE = "/header.jpg";

const TITLE = "LEONS QUEER CALENDAR";

/** tagline: the line under the title (null while it loads: the banner keeps its height). */
export function Hero({ tagline }: { tagline: string | null }) {
  return (
    <>
      <section className="hero" aria-label="Leons Queer Calendar">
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
      </section>

      <p className="hero-tagline">{tagline ?? '\u00a0'}</p>
    </>
  );
}
