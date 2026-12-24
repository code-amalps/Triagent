import { Pipe, PipeTransform } from '@angular/core';

const emailPattern = /[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}/g;
// Ten or more digits in common phone groupings; deliberately avoids ISO dates and short numbers.
const phonePattern = /(?<!\d)(?:\+\d{1,3}[\s.-]?)?(?:\(\d{2,4}\)[\s.-]?|\d{3}[\s.-]?)\d{3}[\s.-]?\d{4}(?!\d)/g;

export function redactSensitiveText(text: string): string {
  return text
    .replace(emailPattern, '[redacted-email]')
    .replace(phonePattern, '[redacted-phone]');
}

export function formatRedactedJson(value: unknown): string {
  if (value === undefined) return '';
  let serialized: string;
  try {
    serialized = JSON.stringify(value, null, 2) ?? String(value);
  } catch {
    serialized = String(value);
  }
  return redactSensitiveText(serialized);
}

@Pipe({ name: 'redactedJson', standalone: true })
export class RedactedJsonPipe implements PipeTransform {
  transform(value: unknown): string {
    return formatRedactedJson(value);
  }
}
