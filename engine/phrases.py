import audioop
from collections import deque

FRAME = 640


class Phrases:
    def __init__(self):
        self.buf = bytearray()
        self.quiet = 0
        self.levels = deque(maxlen=200)

    def feed(self, frame):
        self.buf.extend(frame)
        level = audioop.rms(frame, 2)
        self.levels.append(level)
        self.quiet = self.quiet + 1 if level < 220 else 0
        if self.quiet >= 21 and len(self.buf) >= 450 * FRAME:
            return self.take(len(self.buf))
        if len(self.buf) >= 800 * FRAME:
            # Cut at the quietest 200 ms in the last four seconds.
            levels = list(self.levels)
            center = min(range(5, 195), key=lambda i: sum(levels[i-5:i+5]))
            return self.take(len(self.buf) - (200-center) * FRAME)

    def take(self, n):
        data = bytes(self.buf[:n])
        del self.buf[:n]
        self.quiet = 0
        self.levels.clear()
        return data

    def finish(self):
        return self.take(len(self.buf))


class Progressive(Phrases):
    def feed(self, frame):
        self.buf.extend(frame)
        level = audioop.rms(frame, 2)
        self.levels.append(level)
        self.quiet = self.quiet + 1 if level < 220 else 0
        frames = len(self.buf) // FRAME
        if frames >= 400:
            levels = list(self.levels)
            center = min(range(len(levels)-75, len(levels)-5), key=lambda i: sum(levels[i-4:i+5]))
            cut = (frames - len(levels) + center + 1) * FRAME
        elif frames >= 100 and self.quiet >= 10:
            cut = len(self.buf)
        else:
            return None
        return self.take(cut)
