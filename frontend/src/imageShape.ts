export type ImageShape = 'tall' | 'square' | 'wide';

// Sort an image by its proportions so a popup can size its image column to fit (the event popup and the event form).
export function shapeOf(img: HTMLImageElement): ImageShape {
  const ratio = img.naturalWidth / img.naturalHeight;
  if (ratio < 0.85) return 'tall';
  if (ratio > 1.2) return 'wide';
  return 'square';
}
