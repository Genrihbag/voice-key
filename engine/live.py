import asyncio
import audioop
import base64
import hmac
import io
import re
from difflib import SequenceMatcher
from pathlib import Path
import threading
import wave

from aiohttp import web, WSMsgType
from phrases import Phrases, Progressive, FRAME
from terms import normalize

MODELS = ("whisper-progressive", "whisper-final", "large-v3-turbo")
PROMPT = "React, Docker Compose, TypeScript, nginx, API, GitHub, WebStorm, Redis, PostgreSQL, Proxmox, DentBoard, OpenCode, Whisper."
marks = ".,!?…;:"
lock = threading.Lock()
credit = re.compile(
    r"(?<!\w)субтитры\s+(?:с?делал|создал|создавал)\s*[:—-]?\s*"
    r"(?:dima\s*torzok|дима\s*т[ао]р(?:а?з|ж)ок)\b[.!…]*", re.I)
outro = re.compile(
    r"(?:^|(?<=[.!?…])\s+)(?:продолжение следует|спасибо за просмотр|"
    r"подписывайтесь на (?:наш |мой )?канал|субтитры (?:создавал|создал|сделал))"
    r"(?:[.!?…]+)?$", re.I)


def clean_tail(text, uncertain):
    text = " ".join(credit.sub("",text).split())
    match = outro.search(text)
    if match and (uncertain or text.endswith(("...", "…"))):
        return text[:match.start()].rstrip()
    return text


def has_voice(pcm):
    # One click or a quiet tail must not trigger another pass over the previous phrase.
    voiced = 0
    for i in range(0,len(pcm),FRAME):
        if audioop.rms(pcm[i:i+FRAME],2)>=100:
            voiced += 1
            if voiced>=4:
                return True
    return False


def decode(audio):
    with lock:
        segments, _ = whisper.transcribe(audio, language="ru", vad_filter=True,
            vad_parameters={"threshold":0.55,"min_speech_duration_ms":100},
            beam_size=5, temperature=0.0, initial_prompt=PROMPT,
            without_timestamps=True, no_repeat_ngram_size=4)
        parts = list(segments)
        if not parts:
            return ""
        last = parts[-1]
        text = normalize("".join(s.text for s in parts).strip())
        return clean_tail(text,last.no_speech_prob>0.3 or last.avg_logprob < -0.65)


async def recognize(pcm):
    audio = np.frombuffer(pcm, dtype="<i2").astype("float32") / 32768
    return (await asyncio.to_thread(decode, audio)).split()


def punctuation(text):
    return text[len(text.rstrip(marks)):]


def new_words(previous, revised):
    if len(revised) <= len(previous):
        return None
    before = [w.casefold().strip(marks) for w in previous]
    after = [w.casefold().strip(marks) for w in revised]
    if before != after[:len(before)]:
        anchor = before[-3:]
        if len(anchor)<3 or not all(anchor) or [i for i in range(len(after)-2) if after[i:i+3]==anchor] != [len(before)-3]:
            return None
    suffix = revised[len(previous):]
    return suffix if any(c.isalnum() for word in suffix for c in word) else None


def confirmed(sent, previous, current, final):
    # Never retype a prefix already pasted, even when the last pass changes it.
    prefix = [w.casefold().strip(marks) for w in sent]
    latest = [w.casefold().strip(marks) for w in current]
    start = len(sent)
    if latest[:start] != prefix:
        if not final:
            return []
        matches = SequenceMatcher(None,prefix,latest,autojunk=False).get_matching_blocks()
        if len(matches)>1:
            a,b,n = matches[-2]
            start = b+len(sent)-a
    if final:
        return current[start:]
    end = start
    if previous[:start] != current[:start]:
        return []
    while end < min(len(previous),len(current))-1 and previous[end] == current[end]:
        end += 1
    # A subtitle-like ending may still be incomplete; wait for its context.
    for i in range(start,end):
        if latest[i] in ("продолжение","спасибо","подписывайтесь","субтитры") and (i==0 or punctuation(current[i-1])):
            if (latest[i]=="субтитры" and len(current)-i<=4) or len(current)-i<=2 or outro.fullmatch(" ".join(current[i:])):
                end = i
                break
    return current[start:end]


@web.middleware
async def local(request, handler):
    if request.host != "127.0.0.1:8002" or request.headers.get("Origin"):
        raise web.HTTPForbidden()
    if not hmac.compare_digest(request.headers.get("Authorization", "").encode(), auth):
        raise web.HTTPUnauthorized()
    return await handler(request)


async def models(request):
    return web.json_response({"object":"list", "data":[{"id":MODELS[2],"object":"model","owned_by":"local"}],
                              "modes":MODELS,
                              "device":whisper.model.device, "precision":whisper.model.compute_type})


async def batch(request):
    if not request.content_length or request.content_length > 8*1024*1024:
        raise web.HTTPBadRequest()
    reader = await request.multipart()
    async for part in reader:
        if part.name == "file":
            data = await part.read()
            try:
                with wave.open(io.BytesIO(data)) as wav:
                    if wav.getparams()[:3] != (1,2,16000):
                        raise web.HTTPBadRequest()
                    pcm = wav.readframes(wav.getnframes())
                    if len(pcm) != 2*wav.getnframes():
                        raise web.HTTPBadRequest()
            except (wave.Error, EOFError):
                raise web.HTTPBadRequest()
            return web.json_response({"text":" ".join(await recognize(pcm)) if has_voice(pcm) else ""})
    raise web.HTTPBadRequest()


async def stream(request):
    ws = web.WebSocketResponse(max_msg_size=256000, receive_timeout=60)
    await ws.prepare(request)
    await ws.send_json({"type":"session.created"})
    pending = asyncio.Queue(maxsize=32)
    revision = 0
    committed = False

    async def consume():
        transcript = pending_mark = ""
        prior_audio, prior_words = b"", []
        sent, previous = [], []
        while (item := await pending.get()) is not None:
            audio, preview = item
            if preview and preview != revision:
                continue
            if not has_voice(audio):
                if not preview:
                    prior_audio, prior_words, sent, previous = b"", [], [], []
                continue
            if not progressive:
                transcript = (transcript + " " + " ".join(await recognize(audio))).strip()
                continue
            length = len(prior_audio)+len(audio)
            if length > 16*32000 or (length > 10*32000 and pending_mark in (".","!","?") and audioop.rms(prior_audio[-4800:],2)<220):
                prior_audio, prior_words = b"", []
            revised = await recognize(prior_audio + audio)
            words = new_words(prior_words, revised)
            boundary = pending_mark
            if words and prior_words:
                boundary = punctuation(revised[len(prior_words)-1])
            if words is None and prior_audio and not preview:
                words = await recognize(audio)
            words = words or []
            fresh = confirmed(sent,previous,words,not preview)
            previous = words
            if sent:
                boundary = punctuation(words[len(sent)-1]) if len(words)>=len(sent) else pending_mark
            text = " ".join(fresh)
            body = text.rstrip(marks).rstrip()
            if body:
                if boundary in ("...", "…"):
                    boundary = ""
                delta = (boundary+" " if transcript else "") + body
                pending_mark = punctuation(text)
                transcript += delta
                if not committed or pending.qsize()>1:
                    await ws.send_json({"type":"transcription.delta", "delta":delta})
            if preview:
                sent.extend(fresh)
            else:
                prior_audio, prior_words = audio, words
                sent, previous = [], []
        await ws.send_json({"type":"transcription.done", "text":transcript+pending_mark})

    worker = None
    rest = b""
    try:
        async for msg in ws:
            if msg.type != WSMsgType.TEXT:
                break
            event = msg.json()
            kind = event["type"]
            if worker is None:
                if kind != "session.update" or event["model"] not in MODELS[:2]:
                    raise ValueError("model")
                progressive = event["model"] == MODELS[0]
                phrases = Progressive() if progressive else Phrases()
                worker = asyncio.create_task(consume())
            elif worker.done():
                await worker
                break
            elif kind == "input_audio_buffer.commit":
                committed = True
                revision += 1
                last = phrases.finish() + rest
                if last:
                    pending.put_nowait((last,0))
                pending.put_nowait(None)
                await worker
                break
            elif kind == "input_audio_buffer.append":
                audio = rest + base64.b64decode(event["audio"], validate=True)
                end = len(audio)//FRAME*FRAME
                rest = audio[end:]
                for pos in range(0,end,FRAME):
                    chunk = phrases.feed(audio[pos:pos+FRAME])
                    if chunk:
                        revision += 1
                        pending.put_nowait((chunk,0))
                    elif progressive and len(phrases.buf)%(40*FRAME)==0 and phrases.quiet<10 and pending.empty():
                        revision += 1
                        pending.put_nowait((bytes(phrases.buf),revision))
            else:
                raise ValueError("event")
    except (ValueError, KeyError, TypeError, RuntimeError, asyncio.QueueFull, TimeoutError):
        await ws.send_json({"type":"error","message":"Local GPU transcription failed"})
    finally:
        if worker:
            worker.cancel()
            await asyncio.gather(worker,return_exceptions=True)
    return ws


if __name__ == "__main__":
    token = Path("/run/secrets/token").read_bytes().strip()
    if len(token)!=32:
        raise SystemExit(1)
    auth = b"Bearer "+token
    import numpy as np
    from faster_whisper import WhisperModel
    whisper = WhisperModel("/model",device="cuda",
                           compute_type="float16",local_files_only=True)
    assert whisper.model.device == "cuda"
    # Force CUDA DLL loading and the first encoder pass before advertising readiness.
    whisper.encode(np.zeros((128,3000),dtype=np.float32))
    app = web.Application(middlewares=[local])
    app.router.add_get("/v1/models",models)
    app.router.add_post("/v1/audio/transcriptions",batch)
    app.router.add_get("/v1/realtime",stream)
    web.run_app(app, host="0.0.0.0",port=8002,access_log=None,
                print=lambda _:print(whisper.model.device,whisper.model.compute_type,flush=True))
