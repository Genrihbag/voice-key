use std::io::{self, Read, Write};
use tinyasr::{Event, Files, Models, Session, Transcription, Word};

unsafe extern "C" { fn worker_limits() -> bool; }

fn number(input: &mut impl Read) -> io::Result<usize> {
    let mut bytes = [0; 4];
    input.read_exact(&mut bytes)?;
    Ok(u32::from_le_bytes(bytes) as usize)
}

fn block(input: &mut impl Read, max: usize) -> io::Result<Vec<u8>> {
    let n = number(input)?;
    if n > max { return Err(io::ErrorKind::InvalidData.into()); }
    let mut bytes = vec![0; n];
    input.read_exact(&mut bytes)?;
    Ok(bytes)
}

fn reply(text: &str) -> io::Result<()> {
    let mut out = io::stdout().lock();
    out.write_all(&(text.len() as u32).to_le_bytes())?;
    out.write_all(text.as_bytes())?;
    out.flush()
}

fn append(text: &mut String, words: impl IntoIterator<Item=Word>) {
    for word in words {
        if !word.join && !text.is_empty() { text.push(' '); }
        text.push_str(&word.text);
    }
}

fn main() -> io::Result<()> {
    if !unsafe { worker_limits() } { std::process::exit(7); }
    let mut input = io::stdin().lock();
    let mut models = Models::load(Files {
        asr: &block(&mut input, 128 << 20)?,
        vad: &block(&mut input, 8 << 20)?,
    }).unwrap_or_else(|_| std::process::exit(4));
    models.set_threads(std::thread::available_parallelism().map_or(1, |n| n.get().min(4)));
    if Transcription::new(&models, "ru", 4).is_err() { std::process::exit(4); }
    reply("cpu")?;
    let mut session = None;
    let mut partial = String::new();
    while let Ok(count) = number(&mut input) {
        // High bits: start a new dictation, feed Live audio. Empty Live block flushes it.
        let n = count & 0x3fff_ffff;
        if n > 16000 * 3600 { return Err(io::ErrorKind::InvalidData.into()); }
        let mut bytes = vec![0; n * 2];
        input.read_exact(&mut bytes)?;
        let prompt = block(&mut input, 65536)?;
        let phrases: Vec<_> = std::str::from_utf8(&prompt).unwrap_or("").lines().collect();
        let pcm: Vec<_> = bytes.chunks_exact(2)
            .map(|b| i16::from_le_bytes([b[0], b[1]]) as f32 / 32768.0).collect();
        if count & 0x4000_0000 != 0 {
            if count & 0x8000_0000 != 0 {
                let mut live = Session::new(&models, "ru", Default::default()).unwrap();
                if !phrases.is_empty() { live.set_context_phrases(&phrases, 0.0); }
                session = Some(live);
                partial.clear();
            }
            let live = session.as_mut().ok_or(io::ErrorKind::InvalidData)?;
            let events = if n == 0 { live.finish() } else { live.push(&pcm) };
            let mut committed = String::new();
            for event in events {
                match event {
                    Event::Commit(words) => {
                        append(&mut committed, words);
                        partial.clear();
                    }
                    Event::Partial { open, tail } => {
                        partial.clear();
                        append(&mut partial, open.into_iter().chain(tail));
                    }
                    _ => {}
                }
            }
            if n == 0 { session = None; partial.clear(); }
            reply(&committed)?;
            reply(&partial)?;
            continue;
        }
        let mut file = Transcription::new(&models, "ru", 4).unwrap();
        if !phrases.is_empty() { file.set_context_phrases(&phrases, 0.0); }
        file.push(&pcm);
        file.finish();
        let mut text = String::new();
        append(&mut text, file.flatten());
        reply(&text)?;
    }
    Ok(())
}
