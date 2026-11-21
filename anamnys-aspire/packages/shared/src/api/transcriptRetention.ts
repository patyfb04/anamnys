import api from "@anamnys/shared/api/client";
import type { TranscriptRetention, TranscriptRetentionDays } from "@anamnys/shared/lib/types";

const URL = "/phi/providers/me/transcript-retention";

// Transcript retention setting (F-28). The PUT always carries `days`; an explicit null means "same as the record".
export const transcriptRetentionApi = {
  get: async (): Promise<TranscriptRetention> => {
    const { data } = await api.get<TranscriptRetention>(URL);
    return data;
  },
  save: async (days: TranscriptRetentionDays): Promise<TranscriptRetention> => {
    const { data } = await api.put<TranscriptRetention>(URL, { days });
    return data;
  },
};
