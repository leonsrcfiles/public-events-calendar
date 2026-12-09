import { useEffect, useMemo, useState } from 'react';
import FullCalendar, { type DateClickInfo, type EventClickInfo } from '@fullcalendar/react';
import classicThemePlugin from '@fullcalendar/react/themes/classic';
import dayGridPlugin from '@fullcalendar/react/daygrid';
import listPlugin from '@fullcalendar/react/list';
import interactionPlugin from '@fullcalendar/react/interaction';
import '@fullcalendar/react/skeleton.css';
import '@fullcalendar/react/themes/classic/theme.css';
import '@fullcalendar/react/themes/classic/palette.css';
import { eventsApi, type CalendarEvent, type EventInputData } from './api/events';
import { useAdmin } from './auth/adminContext';
import { CATEGORY_COLORS } from './categories';
import { ContactPage } from './components/ContactPage';
import { EventForm } from './components/EventForm';
import { Hero } from './components/Hero';
import './App.css';

const ALL = 'All events';

type FormState = { event: CalendarEvent | null; initialDate?: string } | null;

type Page = 'calendar' | 'contact';
const CONTACT_HASH = '#/contact';
const pageFromHash = (): Page => (window.location.hash === CONTACT_HASH ? 'contact' : 'calendar');

function App() {
  const admin = useAdmin();
  const [events, setEvents] = useState<CalendarEvent[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [selectedCategory, setSelectedCategory] = useState(ALL);
  const [selectedEvent, setSelectedEvent] = useState<CalendarEvent | null>(null);
  const [form, setForm] = useState<FormState>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [page, setPage] = useState<Page>(pageFromHash);

  // Simple hash routing: #/contact shows the contact page, anything else the calendar.
  useEffect(() => {
    const onHashChange = () => setPage(pageFromHash());
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  // After switching pages, jump to the requested section (e.g. #calendar) or the top.
  useEffect(() => {
    const hash = window.location.hash;
    const target = page === 'calendar' && hash.length > 1 ? document.getElementById(hash.slice(1)) : null;
    if (target) target.scrollIntoView();
    else window.scrollTo(0, 0);
  }, [page]);

  useEffect(() => {
    let cancelled = false;
    eventsApi
      .list()
      .then((data) => {
        if (!cancelled) setEvents(data);
      })
      .catch(() => {
        if (!cancelled) setLoadError("Couldn't load events. Please try again later.");
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });
    return () => {
      cancelled = true;
    };
  }, []);

  const categories = useMemo(() => {
    const fromEvents = events.map((e) => e.category).filter(Boolean);
    return [...new Set([...Object.keys(CATEGORY_COLORS), ...fromEvents])];
  }, [events]);

  const filteredEvents = events.filter(
    (event) => selectedCategory === ALL || event.category === selectedCategory,
  );

  const upcomingEvents = [...filteredEvents]
    .filter((event) => new Date(event.end ?? event.start) >= new Date())
    .sort((a, b) => new Date(a.start).getTime() - new Date(b.start).getTime())
    .slice(0, 5);

  function handleEventClick(info: EventClickInfo) {
    const event = events.find((item) => item.id === info.event.id);
    if (event) setSelectedEvent(event);
  }

  function handleDateClick(info: DateClickInfo) {
    if (admin.isAdmin) setForm({ event: null, initialDate: info.dateStr.slice(0, 10) });
  }

  async function handleSave(data: EventInputData) {
    const token = await admin.getAccessToken();
    const editing = form?.event;
    const saved = editing
      ? await eventsApi.update(editing.id, data, token)
      : await eventsApi.create(data, token);

    setEvents((current) =>
      editing ? current.map((e) => (e.id === saved.id ? saved : e)) : [...current, saved],
    );
    setForm(null);
    setSelectedEvent(saved);
  }

  async function handleDelete(event: CalendarEvent) {
    if (!window.confirm(`Delete "${event.title}"? This can't be undone.`)) return;
    setActionError(null);
    try {
      await eventsApi.remove(event.id, await admin.getAccessToken());
      setEvents((current) => current.filter((e) => e.id !== event.id));
      setSelectedEvent(null);
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Delete failed.');
    }
  }

  async function handleSignIn() {
    setActionError(null);
    try {
      await admin.signIn();
    } catch (err) {
      setActionError(err instanceof Error ? err.message : 'Sign-in failed.');
    }
  }

  function formatEventDate(date: string) {
    return new Date(date).toLocaleDateString('en-US', {
      weekday: 'short',
      month: 'short',
      day: 'numeric',
      hour: 'numeric',
      minute: '2-digit',
    });
  }

  function formatStub(date: string) {
    const d = new Date(date);
    return {
      month: d.toLocaleDateString('en-US', { month: 'short' }).toUpperCase(),
      day: d.getDate(),
    };
  }

  return (
    <div className="app">
      <header className="topbar">
        <a href="/" className="brand">
          <span className="brand-mark" aria-hidden="true">✦</span>
          <span>LEONS QUEER CALENDAR</span>
        </a>

        <nav className="top-nav">
          <a href="#calendar">Calendar</a>
          <a href="#upcoming">Coming up</a>
          <a href={CONTACT_HASH} aria-current={page === 'contact' ? 'page' : undefined}>
            Contact
          </a>
        </nav>

        <div className="topbar-actions">
          {admin.isAdmin && (
            <button className="small-button" onClick={() => setForm({ event: null })}>
              + Add event
            </button>
          )}
          {admin.enabled && !admin.account && (
            <button className="link-button" onClick={handleSignIn}>
              Admin sign in
            </button>
          )}
          {admin.account && (
            <button className="link-button" onClick={() => void admin.signOut()}>
              Sign out
            </button>
          )}
          {!admin.account && <span className="public-label">Seattle</span>}
        </div>
      </header>

      <Hero />

      {page === 'contact' && (
        <main className="main-content">
          <ContactPage />
        </main>
      )}

      {page === 'calendar' && admin.account && !admin.isAdmin && (
        <p className="admin-banner warning">
          You're signed in as {admin.account.username}, but this account isn't an event admin.
        </p>
      )}
      {page === 'calendar' && admin.isAdmin && (
        <p className="admin-banner">
          Admin mode: click a date to add an event, or click an event to edit it.
        </p>
      )}
      {actionError && <p className="admin-banner warning">{actionError}</p>}

      {page === 'calendar' && (
        <main className="main-content">
          <section className="content-grid">
            <div className="calendar-panel" id="calendar" data-color-scheme="dark">
              <div className="panel-heading">
                <div>
                  <h2>What's on</h2>
                </div>
                <span className="event-count">{filteredEvents.length} events</span>
              </div>

              <div className="category-filters">
                {[ALL, ...categories].map((category) => (
                  <button
                    key={category}
                    className={`category-button ${selectedCategory === category ? 'active' : ''}`}
                    onClick={() => setSelectedCategory(category)}
                  >
                    {category}
                  </button>
                ))}
              </div>

              {loadError && <p className="empty-state">{loadError}</p>}

              <FullCalendar
                plugins={[classicThemePlugin, dayGridPlugin, listPlugin, interactionPlugin]}
                initialView="dayGridMonth"
                headerToolbar={{
                  left: 'prev,next today',
                  center: 'title',
                  right: 'dayGridMonth,listMonth',
                }}
                events={filteredEvents.map((e) => ({
                  id: e.id,
                  title: e.title,
                  start: e.start,
                  end: e.end ?? undefined,
                  color: e.color,
                }))}
                eventClick={handleEventClick}
                dateClick={handleDateClick}
                toolbarTitleClass="cal-title"
                dayHeaderClass="cal-dayhead"
                height="auto"
                dayMaxEvents={3}
                weekends={true}
                fixedWeekCount={false}
              />
            </div>

            <aside className="upcoming-panel" id="upcoming">
              <div className="panel-heading">
                <div>
                  <span className="tape tilt-right">Don't miss</span>
                  <h2>Coming up</h2>
                </div>
              </div>

              <div className="upcoming-list">
                {!loading && upcomingEvents.length === 0 && (
                  <p className="empty-state">No upcoming events found.</p>
                )}

                {upcomingEvents.map((event) => (
                  <button
                    className="upcoming-event"
                    key={event.id}
                    onClick={() => setSelectedEvent(event)}
                  >
                    <span className="date-stub">
                      <span className="date-stub-month">{formatStub(event.start).month}</span>
                      <span className="date-stub-day">{formatStub(event.start).day}</span>
                    </span>
                    <span className="upcoming-event-content">
                      <strong>{event.title}</strong>
                      <span>
                        <span className="event-dot" style={{ backgroundColor: event.color }} />
                        {formatEventDate(event.start)}
                      </span>
                      {event.location && <span>{event.location}</span>}
                    </span>
                  </button>
                ))}
              </div>
            </aside>
          </section>
        </main>
      )}

      <footer className="footer">
        <span className="footer-brand">Leons Queer Calendar</span>
        <a className="footer-link" href={CONTACT_HASH}>
          Contact Leon
        </a>
        <span>Seattle, WA</span>
      </footer>

      {selectedEvent && !form && (
        <div className="modal-backdrop" onClick={() => setSelectedEvent(null)}>
          <div className="event-modal" onClick={(e) => e.stopPropagation()}>
            <button
              className="modal-close"
              onClick={() => setSelectedEvent(null)}
              aria-label="Close event details"
            >
              ×
            </button>

            {selectedEvent.category && (
              <span className="modal-category">{selectedEvent.category}</span>
            )}
            <h2>{selectedEvent.title}</h2>
            <p>{selectedEvent.description}</p>

            <div className="event-detail">
              <strong>Date & Time</strong>
              <span>
                {formatEventDate(selectedEvent.start)}
                {selectedEvent.end && ` – ${formatEventDate(selectedEvent.end)}`}
              </span>
            </div>

            {selectedEvent.location && (
              <div className="event-detail">
                <strong>Location</strong>
                <span>{selectedEvent.location}</span>
              </div>
            )}

            {admin.isAdmin ? (
              <div className="form-actions">
                <button className="danger-button" onClick={() => void handleDelete(selectedEvent)}>
                  Delete
                </button>
                <button
                  className="primary-button"
                  onClick={() => setForm({ event: selectedEvent })}
                >
                  Edit event
                </button>
              </div>
            ) : (
              <button className="primary-button" onClick={() => setSelectedEvent(null)}>
                Close details
              </button>
            )}
          </div>
        </div>
      )}

      {form && (
        <div className="modal-backdrop">
          <div className="event-modal wide">
            <EventForm
              key={form.event?.id ?? 'new'}
              event={form.event}
              initialDate={form.initialDate}
              knownCategories={categories}
              onSave={handleSave}
              onCancel={() => setForm(null)}
            />
          </div>
        </div>
      )}
    </div>
  );
}

export default App;
