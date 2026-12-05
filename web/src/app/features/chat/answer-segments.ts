export type Segment = { kind: 'text'; text: string } | { kind: 'cite'; number: number };

const MARKER = /\[(\d{1,2}(?:\s*,\s*\d{1,2})*)\]/g;

/**
 * Splits an answer into plain text and citation markers so the template can render
 * markers as buttons. No innerHTML anywhere: model output is always treated as text (XSS-safe).
 */
export function segmentAnswer(answer: string, validNumbers: ReadonlySet<number>): Segment[] {
  const segments: Segment[] = [];
  let last = 0;

  for (const match of answer.matchAll(MARKER)) {
    const index = match.index ?? 0;
    if (index > last) {
      segments.push({ kind: 'text', text: answer.slice(last, index) });
    }

    for (const part of match[1].split(',')) {
      const n = Number(part.trim());
      if (validNumbers.has(n)) {
        segments.push({ kind: 'cite', number: n });
      }
    }

    last = index + match[0].length;
  }

  if (last < answer.length) {
    segments.push({ kind: 'text', text: answer.slice(last) });
  }

  return segments;
}
