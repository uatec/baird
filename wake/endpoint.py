"""Decides when a spoken request has ended, from one speech/no-speech answer per audio frame."""


class Endpointer:
    def __init__(self, silence_ms=800, max_s=8, no_speech_s=4, frame_ms=30):
        self._silence_ms = silence_ms
        self._max_ms = max_s * 1000
        self._no_speech_ms = no_speech_s * 1000
        self._frame_ms = frame_ms
        self._elapsed = 0
        self._quiet = 0
        self._spoken = False

    def feed(self, is_speech):
        """"done" when there is a request to hand over, "nothing" when nobody spoke, None to keep recording."""
        self._elapsed += self._frame_ms
        if is_speech:
            self._spoken = True
            self._quiet = 0
        else:
            self._quiet += self._frame_ms

        if self._spoken:
            if self._quiet >= self._silence_ms or self._elapsed >= self._max_ms:
                return "done"
        elif self._elapsed >= min(self._no_speech_ms, self._max_ms):
            return "nothing"
        return None
