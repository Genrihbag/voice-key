import re
from difflib import SequenceMatcher

marks = ".,!?…;:"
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
