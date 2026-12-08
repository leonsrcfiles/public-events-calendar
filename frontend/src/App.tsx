
import { useState } from 'react';
import FullCalendar, {
  type DateClickInfo,
  type EventClickInfo,
  type EventInput,
} from '@fullcalendar/react';
import classicThemePlugin from '@fullcalendar/react/themes/classic';
import dayGridPlugin from '@fullcalendar/react/daygrid';
import listPlugin from '@fullcalendar/react/list';
import interactionPlugin from '@fullcalendar/react/interaction';
import '@fullcalendar/react/skeleton.css';
import '@fullcalendar/react/themes/classic/theme.css';
import '@fullcalendar/react/themes/classic/palette.css';
import './App.css';

type CalendarEvent = EventInput & {
  id: string;
  title: string;
  start: string;
  category: string;
  description: string;
  location: string;
  color: string;
};

const events: CalendarEvent[] = [
  {
    id: '1',
    title: 'Community Winter Market',
    start: '2026-12-09T10:00:00',
    category: 'Community',
    description: 'Explore local vendors, handmade gifts, and seasonal treats.',
    location: 'Downtown Community Center',
    color: '#2563eb',
  },
  {
    id: '2',
    title: 'Holiday Volunteer Day',
    start: '2026-12-12T09:00:00',
    category: 'Volunteer',
    description: 'Help organize donations and support local families.',
    location: 'Community Food Bank',
    color: '#059669',
  },
  {
    id: '3',
    title: 'Local Artists Showcase',
    start: '2026-12-15T18:00:00',
    category: 'Arts',
    description: 'An evening celebrating local artists and creative work.',
    location: 'Arts & Culture Center',
    color: '#9333ea',
  },
  {
    id: '4',
    title: 'Neighborhood Run',
    start: '2026-12-19T08:00:00',
    category: 'Fitness',
    description: 'A casual community run. All fitness levels welcome.',
    location: 'Riverside Park',
    color: '#ea580c',
  },
  {
    id: '5',
    title: 'Winter Craft Workshop',
    start: '2026-12-21T13:00:00',
    category: 'Arts',
    description: 'Learn seasonal crafting techniques with local instructors.',
    location: 'Public Library',
    color: '#9333ea',
  },
  {
    id: '6',
    title: 'New Year Community Celebration',
    start: '2026-12-31T19:00:00',
    category: 'Community',
    description: 'Celebrate the end of the year with your community.',
    location: 'Town Square',
    color: '#2563eb',
  },
];

const categories = ['All events', 'Community', 'Arts', 'Volunteer', 'Fitness'];

function App() {
  const [selectedCategory, setSelectedCategory] = useState('All events');
  const [selectedEvent, setSelectedEvent] = useState<CalendarEvent | null>(null);

  const filteredEvents = events.filter(
    (event) =>
      selectedCategory === 'All events' ||
      event.category === selectedCategory
  );

  const upcomingEvents = [...filteredEvents]
    .filter((event) => new Date(event.start) >= new Date())
    .sort(
      (a, b) =>
        new Date(a.start).getTime() - new Date(b.start).getTime()
    )
    .slice(0, 5);

  function handleEventClick(info: EventClickInfo) {
    const event = events.find((item) => item.id === info.event.id);
    if (event) setSelectedEvent(event);
  }

  function handleDateClick(info: DateClickInfo) {
    alert(`Selected date: ${info.dateStr}`);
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

  return (
    <div className="app">
      <header className="topbar">
        <a href="/" className="brand">
          <span className="brand-icon">C</span>
          <span>Community Calendar</span>
        </a>

        <nav className="top-nav">
          <a href="#calendar">Calendar</a>
          <a href="#upcoming">Upcoming Events</a>
        </nav>

        <span className="public-label">Public Calendar</span>
      </header>

      <main className="main-content">
        <section className="page-heading">
          <div>
            <p className="eyebrow">DISCOVER WHAT'S HAPPENING</p>
            <h1>Events & Activities</h1>
            <p className="subtitle">
              Find local events, connect with your community, and get involved.
            </p>
          </div>
        </section>

        <section className="content-grid">
          <div className="calendar-panel" id="calendar">
            <div className="panel-heading">
              <div>
                <h2>Event Calendar</h2>
                <p>Browse upcoming events and activities.</p>
              </div>
              <span className="event-count">
                {filteredEvents.length} events
              </span>
            </div>

            <div className="category-filters">
              {categories.map((category) => (
                <button
                  key={category}
                  className={`category-button ${
                    selectedCategory === category ? 'active' : ''
                  }`}
                  onClick={() => setSelectedCategory(category)}
                >
                  {category}
                </button>
              ))}
            </div>

            <FullCalendar
              plugins={[classicThemePlugin, dayGridPlugin, listPlugin, interactionPlugin]}
              initialView="dayGridMonth"
              initialDate="2026-12-07"
              headerToolbar={{
                left: 'prev,next today',
                center: 'title',
                right: 'dayGridMonth,listMonth',
              }}
              events={filteredEvents}
              eventClick={handleEventClick}
              dateClick={handleDateClick}
              height="auto"
              dayMaxEvents={3}
              weekends={true}
              fixedWeekCount={false}
            />
          </div>

          <aside className="upcoming-panel" id="upcoming">
            <div className="panel-heading">
              <div>
                <h2>Upcoming Events</h2>
                <p>Don't miss what's coming up.</p>
              </div>
            </div>

            <div className="upcoming-list">
              {upcomingEvents.length === 0 && (
                <p className="empty-state">No upcoming events found.</p>
              )}

              {upcomingEvents.map((event) => (
                <button
                  className="upcoming-event"
                  key={event.id}
                  onClick={() => setSelectedEvent(event)}
                >
                  <span
                    className="event-indicator"
                    style={{ backgroundColor: event.color }}
                  />
                  <span className="upcoming-event-content">
                    <strong>{event.title}</strong>
                    <span>{formatEventDate(event.start)}</span>
                    <span>{event.location}</span>
                  </span>
                </button>
              ))}
            </div>
          </aside>
        </section>
      </main>

      <footer className="footer">
        <span>Community Calendar</span>
        <span>Discover. Connect. Participate.</span>
      </footer>

      {selectedEvent && (
        <div
          className="modal-backdrop"
          onClick={() => setSelectedEvent(null)}
        >
          <div
            className="event-modal"
            onClick={(e) => e.stopPropagation()}
          >
            <button
              className="modal-close"
              onClick={() => setSelectedEvent(null)}
              aria-label="Close event details"
            >
              ×
            </button>

            <span className="modal-category">{selectedEvent.category}</span>
            <h2>{selectedEvent.title}</h2>
            <p>{selectedEvent.description}</p>

            <div className="event-detail">
              <strong>Date & Time</strong>
              <span>{formatEventDate(selectedEvent.start)}</span>
            </div>

            <div className="event-detail">
              <strong>Location</strong>
              <span>{selectedEvent.location}</span>
            </div>

            <button
              className="primary-button"
              onClick={() => setSelectedEvent(null)}
            >
              Close details
            </button>
          </div>
        </div>
      )}
    </div>
  );
}

export default App;
