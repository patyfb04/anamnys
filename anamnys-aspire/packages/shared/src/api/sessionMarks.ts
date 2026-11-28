import api from "@anamnys/shared/api/client";

// A moment marked during the session recording (F-42). excerpt is null when nothing was said in its window.
export interface SessionMark {
  id: string;
  atMs: number;
  label: string | null;
  excerpt: { id: string; quote: string } | null;
}

export const MARK_LABEL_MAX = 80;

export const marksKey = (noteId: string) => ["note-marks", noteId] as const;

const base = (noteId: string) => `/phi/notes/${noteId}/marks`;

// Errors: 404 (not this provider's note or mark), 409 note_signed, 400 invalid_label (ApiError.code).
export const sessionMarksApi = {
  list: async (noteId: string): Promise<SessionMark[]> => {
    const { data } = await api.get<SessionMark[]>(base(noteId));
    return data;
  },
  relabel: async (noteId: string, id: string, label: string | null): Promise<void> => {
    await api.patch(`${base(noteId)}/${id}`, { label });
  },
  remove: async (noteId: string, id: string): Promise<void> => {
    await api.delete(`${base(noteId)}/${id}`);
  },
};
