import { useEffect, useRef, useState, type ChangeEvent, type ClipboardEvent } from 'react';
import { suggestionsApi, type PasteResult } from '../api/bot';
import type { Location } from '../api/locations';

type Props = {
  locations: Location[];
  getAccessToken: () => Promise<string>;
  /** Called after Claude has read the post. */
  onRead: (result: PasteResult) => void;
};

type Picked = { blob: Blob; preview: string };

const MAX_IMAGES = 4;
const MAX_TEXT = 10000;
// Claude reads images best up to about 1568px on the long side; bigger ones only cost more.
const MAX_SIDE = 1568;
const MAX_BYTES = 5 * 1024 * 1024;

/** Scales big screenshots down and re-encodes them as JPEG, so uploads stay small. */
async function shrink(file: File): Promise<Blob> {
  if (file.type === 'image/gif') {
    if (file.size > MAX_BYTES) throw new Error('GIFs can be up to 5 MB.');
    return file;
  }
  const bitmap = await createImageBitmap(file);
  try {
    const scale = Math.min(1, MAX_SIDE / Math.max(bitmap.width, bitmap.height));
    if (scale === 1 && file.size <= MAX_BYTES && ['image/jpeg', 'image/png', 'image/webp'].includes(file.type)) {
      return file;
    }
    const canvas = document.createElement('canvas');
    canvas.width = Math.round(bitmap.width * scale);
    canvas.height = Math.round(bitmap.height * scale);
    canvas.getContext('2d')?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    return await new Promise<Blob>((resolve, reject) =>
      canvas.toBlob((blob) => (blob ? resolve(blob) : reject(new Error('Couldn’t read that image.'))), 'image/jpeg', 0.88),
    );
  } finally {
    bitmap.close();
  }
}

const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;

function summary(r: PasteResult) {
  if (r.found === 0) return 'Claude didn’t find any upcoming events in that.';
  const parts = [`Found ${plural(r.found, 'event')}`];
  if (r.added.length) parts.push(`${r.added.length} added to the list below`);
  if (r.duplicates) parts.push(`${r.duplicates} already on the calendar or waiting for review`);
  if (r.outOfRange) parts.push(`${r.outOfRange} in the past or too far ahead`);
  return `${parts.join(', ')}.`;
}

export function PastePost({ locations, getAccessToken, onRead }: Props) {
  const [text, setText] = useState('');
  const [images, setImages] = useState<Picked[]>([]);
  const [locationId, setLocationId] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const [error, setError] = useState<string | null>(null);

  // Free the preview URLs when the panel closes.
  const imagesRef = useRef(images);
  useEffect(() => {
    imagesRef.current = images;
  }, [images]);
  useEffect(() => () => imagesRef.current.forEach((p) => URL.revokeObjectURL(p.preview)), []);

  async function addFiles(files: File[]) {
    setError(null);
    setMessage(null);
    const room = MAX_IMAGES - images.length;
    if (room <= 0) {
      setError(`Up to ${MAX_IMAGES} images at a time.`);
      return;
    }
    if (files.length > room) setError(`Only the first ${room} image${room === 1 ? '' : 's'} were added (up to ${MAX_IMAGES}).`);
    try {
      const picked = await Promise.all(
        files.slice(0, room).map(async (file) => {
          const blob = await shrink(file);
          return { blob, preview: URL.createObjectURL(blob) };
        }),
      );
      setImages((current) => [...current, ...picked]);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Couldn’t read that image.');
    }
  }

  // Ctrl+V anywhere in the box: images are added; text pastes into the text box as normal.
  function handlePaste(e: ClipboardEvent<HTMLDivElement>) {
    const files = Array.from(e.clipboardData.files).filter((f) => f.type.startsWith('image/'));
    if (files.length === 0) return;
    e.preventDefault();
    if (!busy) void addFiles(files);
  }

  function handleFiles(e: ChangeEvent<HTMLInputElement>) {
    const files = Array.from(e.target.files ?? []);
    e.target.value = '';
    if (files.length) void addFiles(files);
  }

  function removeImage(index: number) {
    setImages((current) => {
      URL.revokeObjectURL(current[index].preview);
      return current.filter((_, i) => i !== index);
    });
  }

  async function read() {
    setBusy(true);
    setError(null);
    setMessage(null);
    try {
      const form = new FormData();
      form.append('text', text.trim());
      if (locationId) form.append('locationId', locationId);
      images.forEach((p, i) => form.append('files', p.blob, `pasted-${i + 1}.${p.blob.type === 'image/gif' ? 'gif' : 'jpg'}`));
      const result = await suggestionsApi.read(form, await getAccessToken());
      setMessage(summary(result));
      if (result.found > 0) {
        images.forEach((p) => URL.revokeObjectURL(p.preview));
        setImages([]);
        setText('');
      }
      onRead(result);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Couldn’t read that.');
    } finally {
      setBusy(false);
    }
  }

  const empty = !text.trim() && images.length === 0;

  return (
    <div className="paste-post" onPaste={handlePaste}>
      <h3>Paste a post</h3>
      <p className="manager-hint">
        Screenshot a flyer or post (Instagram, a story, anywhere), click in this box and press Ctrl+V. Add the caption
        too if it has details. Claude reads it and adds what it finds to the list below.
      </p>

      {images.length > 0 && (
        <div className="paste-images">
          {images.map((p, i) => (
            <span key={p.preview} className="paste-image">
              <img src={p.preview} alt={`Pasted image ${i + 1}`} />
              <button type="button" onClick={() => removeImage(i)} disabled={busy} aria-label={`Remove image ${i + 1}`}>
                ×
              </button>
            </span>
          ))}
        </div>
      )}

      <textarea
        value={text}
        onChange={(e) => setText(e.target.value)}
        rows={3}
        maxLength={MAX_TEXT}
        placeholder="Paste screenshots here (Ctrl+V), and/or the caption text"
        aria-label="Caption or post text"
        disabled={busy}
      />

      <div className="paste-actions">
        <label className="secondary-button file-button">
          Add images
          <input type="file" accept="image/jpeg,image/png,image/gif,image/webp" multiple onChange={handleFiles} disabled={busy} />
        </label>
        <select value={locationId} onChange={(e) => setLocationId(e.target.value)} aria-label="Location" disabled={busy}>
          <option value="">Location: work it out</option>
          {locations.map((l) => (
            <option key={l.id} value={l.id}>
              {l.name}
            </option>
          ))}
        </select>
        <button type="button" className="row-button" onClick={() => void read()} disabled={busy || empty}>
          {busy ? 'Reading…' : 'Read with Claude'}
        </button>
      </div>

      {message && <p className="paste-message">{message}</p>}
      {error && <p className="form-error">{error}</p>}
    </div>
  );
}
