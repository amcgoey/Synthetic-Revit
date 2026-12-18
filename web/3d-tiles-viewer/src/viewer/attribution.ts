const DEFAULT_ATTRIBUTION_TEXT = 'Map data © Google';

export interface CreditContainerLike {
  innerHTML?: string | null;
  textContent?: string | null;
}

function decodeHtmlEntities(input: string): string {
  return input
    .replace(/&copy;|&#169;/gi, '©')
    .replace(/&reg;|&#174;/gi, '®')
    .replace(/&amp;/gi, '&')
    .replace(/&lt;/gi, '<')
    .replace(/&gt;/gi, '>')
    .replace(/&quot;/gi, '"')
    .replace(/&#39;|&apos;/gi, "'")
    .replace(/&nbsp;/gi, ' ');
}

export function extractAttributionText(
  creditContainer: CreditContainerLike | null | undefined,
  tilesetCopyright?: string | null
): string {
  if (creditContainer) {
    const rawHtml = typeof creditContainer.innerHTML === 'string' ? creditContainer.innerHTML : '';
    const rawText = typeof creditContainer.textContent === 'string' ? creditContainer.textContent : '';

    const source =
      rawHtml.trim().length > 0
        ? decodeHtmlEntities(rawHtml.replace(/<[^>]+>/g, '\n'))
        : rawText;

    if (source.trim().length > 0) {
      const seen = new Set<string>();
      const parts: string[] = [];

      for (const rawPart of source.split(/[\n\r•;|]+/)) {
        const normalized = rawPart.replace(/\s+/g, ' ').trim();
        if (normalized.length === 0) {
          continue;
        }
        if (normalized.toLowerCase() === 'data attribution') {
          continue;
        }
        const key = normalized.toLowerCase();
        if (!seen.has(key)) {
          seen.add(key);
          parts.push(normalized);
        }
      }

      if (parts.length > 0) {
        return parts.join(' • ');
      }
    }
  }

  const trimmedCopyright = typeof tilesetCopyright === 'string' ? tilesetCopyright.trim() : '';
  return trimmedCopyright.length > 0 ? trimmedCopyright : DEFAULT_ATTRIBUTION_TEXT;
}
