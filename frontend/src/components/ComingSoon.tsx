// Placeholder page shown to visitors until the site launches. See src/launch.ts.
import './ComingSoon.css';

export function ComingSoon() {
  return (
    <main className="coming-soon">
      <div className="coming-soon-inner">
        <span className="coming-soon-star" aria-hidden="true">✦</span>
        <h1 className="coming-soon-title">
          <span>LEONS</span> <span>QUEER</span> <span>CALENDAR</span>
        </h1>
        <p className="coming-soon-kicker">COMING SOON</p>
        <p className="coming-soon-text">
          Dance parties, drag, art, social nights and more: queer events happening in Seattle, all in one calendar.
        </p>
        <p className="coming-soon-tagline">YOUR PRESENCE IS A GIFT. BE GENEROUS.</p>
      </div>
    </main>
  );
}
