/**
 * December 2026: the files chosen on the New document page, handed to the upload batch page that
 * reads them. In memory only: File objects cannot go in the URL, and a reload simply shows the
 * batch with the files that were already uploaded.
 */
const pending = new Map<string, File[]>();

export function handOffFiles(batchId: string, files: File[]): void {
  pending.set(batchId, files);
}

export function takeHandedOffFiles(batchId: string): File[] {
  const files = pending.get(batchId) ?? [];
  pending.delete(batchId);
  return files;
}
