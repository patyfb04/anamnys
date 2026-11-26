import { useQuery } from "@tanstack/react-query";
import { providerRoomApi, roomSettingsApi } from "@anamnys/shared/api/ownRoom";

export const ROOM_SETTINGS_KEY = ["room-settings"] as const;
export const roomViewKey = (appointmentId: string) => ["own-room", appointmentId] as const;

// "Oferecer sala Anamnys nas consultas online" (Settings → Agenda). Off when unknown.
export function useRoomSettings() {
  return useQuery({ queryKey: ROOM_SETTINGS_KEY, queryFn: roomSettingsApi.get, staleTime: 60_000 });
}

// The appointment's room (state, opening time, TURN credentials). Not refetched on focus: the call takes its ICE
// servers once, when it opens.
export function useRoomView(appointmentId: string, enabled: boolean) {
  return useQuery({
    queryKey: roomViewKey(appointmentId),
    queryFn: () => providerRoomApi.get(appointmentId),
    enabled: enabled && !!appointmentId,
    staleTime: 30_000,
    refetchOnWindowFocus: false,
    retry: false,
  });
}
