import re
from pathlib import Path

# Ustno TECH_PACK, a9fc781852278b39a9fec930bc31a18fb5f51825 (MIT, see LICENSE.ustno).
aliases = dict(line.split("\t") for line in Path(__file__).with_name("ustno.tsv").read_text(encoding="utf-8").splitlines())
aliases.update({
    "дентборд":"DentBoard", "дент борд":"DentBoard", "опенкод":"OpenCode", "опен код":"OpenCode",
    "проксмокс":"Proxmox", "проксмокс ве":"Proxmox VE", "графана":"Grafana", "прометеус":"Prometheus",
    "вайргард":"WireGuard", "ваергард":"WireGuard", "хапрокси":"HAProxy", "хэйч эй прокси":"HAProxy",
    "майн ио":"MinIO", "минио":"MinIO", "гитхаб экшнс":"GitHub Actions", "пул реквест":"pull request",
    "пулл реквест":"pull request", "полреквест":"pull request", "пулреквест":"pull request",
    "си ай":"CI", "си ай си ди":"CI/CD",
    "некст джей эс":"Next.js", "некст джи эс":"Next.js", "нест джей эс":"NestJS",
    "нест джи эс":"NestJS", "нестджс":"NestJS", "нод джей эс":"Node.js",
    "пэ эн пэ эм":"pnpm", "пи эн пи эм":"pnpm", "эн пи эм":"npm",
    "вебсокет":"WebSocket", "веб сокет":"WebSocket", "дриззл орм":"Drizzle ORM", "дриззл":"Drizzle",
    "булл эм кью":"BullMQ", "витест":"Vitest", "и эс линт":"ESLint", "приттиер":"Prettier",
    "капаситор":"Capacitor", "радикс ю ай":"Radix UI", "танстек":"TanStack", "типтап":"Tiptap",
    "сваггер":"Swagger", "постгрес кью эл":"PostgreSQL", "эс кью эл":"SQL", "эс кью эль":"SQL",
    "вс код":"VS Code", "ви эс код":"VS Code", "джетбрейнс":"JetBrains", "повершелл":"PowerShell",
    "пауршелл":"PowerShell", "паракит":"Parakeet", "паракейт":"Parakeet", "виспер турбо":"Whisper Turbo",
    "клоудфлер":"Cloudflare", "клоудфлэр":"Cloudflare", "клод код":"Claude Code",
    "чат джи пи ти":"ChatGPT", "ха́ггинг фейс":"Hugging Face", "хаггинг фейс":"Hugging Face",
    "докер компоус":"Docker Compose", "докер компоуз":"Docker Compose", "докер композ":"Docker Compose",
    "докер компауз":"Docker Compose", "докер файл":"Dockerfile", "докерфайл":"Dockerfile",
    "вебшторм":"WebStorm", "энджин икс":"nginx", "эй пи ай":"API", "джей сон":"JSON",
})
pattern = re.compile(r"(?<![\w/@.])(?:" + "|".join(map(re.escape, sorted(aliases,key=len,reverse=True))) + r")(?![\w/@])", re.I)

# Whole words only: "редис", "реакты" and "постгрес" can be ambiguous in ordinary speech.
TERMS = {
    "Docker Compose": r"докер[ -]?(?:компоуз|компауз|композ)",
    "Docker": r"докер",
    "React": r"реакт",
    "TypeScript": r"тайп[ -]?скрипт",
    "nginx": r"(?:энджин|энжин)[ -]?(?:икс|кс)|нгинкс",
    "API": r"эй[ -]?пи[ -]?ай",
    "GitHub": r"гит[ -]?хаб",
    "WebStorm": r"веб[ -]?шторм",
    "PostgreSQL": r"постгрес[ -]?кью[ -]?эль",
}


def normalize(text):
    # Split Russian sentence boundaries, but leave initials, domains and versions alone.
    text = re.sub(r"(?<=[а-яёА-ЯЁ]{2})\.(?=[А-ЯЁ][а-яё])", ". ", text)
    text = pattern.sub(lambda m: aliases.get(m[0].lower(), m[0]), text)
    for term, variants in TERMS.items():
        text = re.sub(rf"(?<![\w/@.])(?:{variants})(?!\w)", term, text, flags=re.I)
    return text


if __name__ == "__main__":
    assert normalize("Готово.Проверь Next.js 3.14 и А.С. Пушкина.") == "Готово. Проверь Next.js 3.14 и А.С. Пушкина."
    assert normalize("Отправь полреквест.") == "Отправь pull request."
    assert normalize("ДОКЕР компоуз и тайпскрипт, гитхаб.") == "Docker Compose и TypeScript, GitHub."
    assert normalize("реактор, редис, докеры, /докер") == "реактор, редис, докеры, /докер"
    assert normalize("Сиди, пока режу редис. Открой гитхаб экшнс и проксмокс.") == "Сиди, пока режу редис. Открой GitHub Actions и Proxmox."
