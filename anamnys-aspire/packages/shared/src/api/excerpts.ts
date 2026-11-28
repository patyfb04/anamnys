import api from "@anamnys/shared/api/client";
import type { ExcerptPassage, TranscriptPassage } from "@anamnys/shared/lib/types";

export const excerptsApi = {
  get: async (id: string): Promise<ExcerptPassage> => {
    const { data } = await api.get<ExcerptPassage>(`/phi/providers/me/excerpts/${id}`);
    return data;
  },
  // Same endpoint, for a transcript reference (a marked moment's passage).
  getTranscript: async (id: string): Promise<TranscriptPassage> => {
    const { data } = await api.get<TranscriptPassage>(`/phi/providers/me/excerpts/${id}`);
    return data;
  },
};
