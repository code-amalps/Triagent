import { HttpResponse } from '@angular/common/http';

/** Saves a file download, preferring the server-provided filename. */
export function saveDownload(response: HttpResponse<Blob>, fallbackName: string): void {
  const blob = response.body;
  if (!blob) {
    return;
  }

  const disposition = response.headers.get('content-disposition') ?? '';
  const match = /filename\*?=(?:UTF-8''|")?([^";]+)"?/i.exec(disposition);
  const fileName = match?.[1]?.trim() || fallbackName;

  const url = URL.createObjectURL(blob);
  const anchor = document.createElement('a');
  anchor.href = url;
  anchor.download = fileName;
  anchor.rel = 'noopener';
  document.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
  URL.revokeObjectURL(url);
}
