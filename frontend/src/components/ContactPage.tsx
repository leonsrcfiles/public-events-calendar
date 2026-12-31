import { useEffect, useRef, useState, type FormEvent } from 'react';
import { sendContactMessage } from '../api/contact';

export function ContactPage() {
  const [name, setName] = useState('');
  const [email, setEmail] = useState('');
  const [subject, setSubject] = useState('');
  const [message, setMessage] = useState('');
  const [website, setWebsite] = useState(''); // honeypot
  const [sending, setSending] = useState(false);
  const [sent, setSent] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // The form gives way to a thank-you: move the keyboard (and screen readers) there with it.
  const sentRef = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (sent) sentRef.current?.focus();
  }, [sent]);

  async function handleSubmit(e: FormEvent) {
    e.preventDefault();
    setError(null);
    setSending(true);
    try {
      await sendContactMessage({
        name: name.trim(),
        email: email.trim(),
        subject: subject.trim(),
        message: message.trim(),
        website,
      });
      setSent(true);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Something went wrong.');
    } finally {
      setSending(false);
    }
  }

  function reset() {
    setSubject('');
    setMessage('');
    setSent(false);
  }

  return (
    <section className="contact-panel" id="contact">
      <div className="panel-heading">
        <div>
          <h2>Contact Leon</h2>
        </div>
      </div>

      <p className="contact-intro">
        Need to reach out?
        Be patient, I'm doing this for love of the game.
      </p>

      {sent ? (
        <div className="contact-sent" ref={sentRef} tabIndex={-1}>
          <h3>Message sent ✦</h3>
          <p>Thanks, {name.trim() || 'friend'}. I'll reply to {email.trim()} soon.</p>
          <div className="form-actions">
            <button type="button" className="secondary-button" onClick={reset}>
              Send another
            </button>
            <a className="primary-button button-link" href="#calendar">
              Back to the calendar
            </a>
          </div>
        </div>
      ) : (
        <form className="event-form contact-form" onSubmit={handleSubmit}>
          <div className="form-row">
            <label>
              Your name
              <input
                value={name}
                onChange={(e) => setName(e.target.value)}
                required
                maxLength={100}
                autoComplete="name"
              />
            </label>
            <label>
              Your email
              <input
                type="email"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
                required
                maxLength={254}
                autoComplete="email"
              />
            </label>
          </div>

          <label>
            Subject (optional)
            <input value={subject} onChange={(e) => setSubject(e.target.value)} maxLength={150} />
          </label>

          <label>
            Message
            <textarea
              value={message}
              onChange={(e) => setMessage(e.target.value)}
              rows={7}
              required
              minLength={10}
              maxLength={5000}
            />
          </label>

          {/* Hidden from people; bots tend to fill it in. */}
          <label className="contact-honeypot" aria-hidden="true">
            Website
            <input
              tabIndex={-1}
              autoComplete="off"
              value={website}
              onChange={(e) => setWebsite(e.target.value)}
            />
          </label>

          {error && <p className="form-error" role="alert">{error}</p>}

          <button type="submit" className="primary-button" disabled={sending}>
            {sending ? 'Sending…' : 'Send message'}
          </button>
        </form>
      )}
    </section>
  );
}
