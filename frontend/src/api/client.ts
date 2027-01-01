import type { KimodoStatusDto, ModelDto, MotionDto } from './types';

export interface UploadFile {
  file: File;
  /** Folder-relative path ("model/tex/a.png"); defaults to the file name. */
  path?: string;
}

async function parseResponse<T>(res: Response): Promise<T> {
  if (!res.ok) {
    let message = `${res.status} ${res.statusText}`;
    try {
      const body = await res.json();
      if (body?.error) message = body.error;
    } catch {
      /* not JSON */
    }
    throw new Error(message);
  }
  return (await res.json()) as T;
}

/** `inUse`: upload ids of the models on screen, whose files the server must keep. */
export async function uploadModel(files: UploadFile[], inUse: readonly string[] = []): Promise<ModelDto> {
  const form = new FormData();
  for (const f of files) {
    form.append('files', f.file, f.file.name);
    form.append('paths', f.path ?? f.file.name);
  }
  for (const id of new Set(inUse)) form.append('inUse', id);
  return parseResponse<ModelDto>(await fetch('/api/models', { method: 'POST', body: form }));
}

export async function loadModelFromUpload(uploadId: string, pmx: string): Promise<ModelDto> {
  const url = `/api/uploads/${encodeURIComponent(uploadId)}/model?pmx=${encodeURIComponent(pmx)}`;
  return parseResponse<ModelDto>(await fetch(url));
}

export async function uploadMotion(file: File): Promise<MotionDto> {
  const form = new FormData();
  form.append('file', file, file.name);
  return parseResponse<MotionDto>(await fetch('/api/motions', { method: 'POST', body: form }));
}

export async function getKimodoStatus(signal?: AbortSignal): Promise<KimodoStatusDto> {
  return parseResponse<KimodoStatusDto>(await fetch('/api/kimodo/status', { signal }));
}

export interface GenerateMotionRequest {
  uploadId: string;
  pmxPath: string;
  /** English text prompt. */
  prompt: string;
  /** Length in seconds. */
  duration: number;
  /** Key thinning done by the backend (default normal). */
  reduce?: KeyReduce;
}

export type KeyReduce = 'none' | 'low' | 'normal' | 'high';

/** Generates a motion with Kimodo for the loaded model (returned as a VMD motion, 30 fps). */
export async function generateMotion(req: GenerateMotionRequest, signal?: AbortSignal): Promise<MotionDto> {
  const res = await fetch('/api/kimodo/generate', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(req),
    signal,
  });
  return parseResponse<MotionDto>(res);
}

/** Japanese (or rough English) motion description -> English Kimodo prompt (Claude API). */
export async function translatePrompt(text: string, signal?: AbortSignal): Promise<{ prompt: string; model: string }> {
  const res = await fetch('/api/kimodo/translate', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ text }),
    signal,
  });
  return parseResponse<{ prompt: string; model: string }>(res);
}
