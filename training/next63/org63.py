"""AG-RuOrg. Оценка названия организации для отказа от маски PERSON в паре слов."""
import json
import math
from pathlib import Path
import re
from zlib import crc32

ROOT = Path(__file__).resolve().parent
MODEL = ROOT / 'models/org63.json'
WORD = r'[а-я]+(?:-[а-я]+)*'
PAIR = re.compile(rf'({WORD})(?:\s*,\s*|\s+)({WORD})')
# Общие названия юридических лиц, учреждений и сферы их деятельности.
INDUSTRY = set('''банк банкинг групп группа холдинг сервис партнер консалтинг консалт
финанс капитал лизинг инвест аудит логистика девелопмент недвижимость инжиниринг
энерго нефть газ строй металл агро фарма медиа пресс телеком связь софт маркет
трейд экспорт импорт транс транспорт моторс снаб корпорация компания фонд бюро
фабрика лига университет академия издательство ассоциация агентство союз трест
институт биржа дирекция театр завод школа центр палата колледж альянс федерация
партнерство госпиталь клиника комбинат кооператив ассамблея совет консорциум'''.split())
ORG_END = ('банк', 'пром', 'транс', 'строй', 'телеком', 'энерго', 'нефть', 'холдинг', 'инвест')
ADJECTIVE = ('ский', 'ская', 'ское', 'ские', 'ний', 'ная', 'ный', 'ное', 'ные', 'ого', 'ому')
FAMILY = ('ов', 'ова', 'ев', 'ева', 'ин', 'ина', 'енко', 'чук', 'ович', 'евич', 'овна', 'евна')


def normalize(text):
    """Сводит регистр, ё и дефисы, оставляет знаки препинания для проверки границ."""
    return text.lower().replace('ё', 'е').replace('‑', '-').replace('‐', '-')


def tokens(text):
    """Возвращает только точную пару слов, с запятой между ними либо без неё."""
    match = PAIR.fullmatch(normalize(text.strip()))
    return match.groups() if match else ()


def features(pair):
    """Учитывает позицию слова, отрасль, границы n-грамм и сочетания окончаний."""
    yield 'bias'
    for pos, word in enumerate(pair):
        prefix = str(pos)
        yield 'w:' + word
        yield prefix + ':' + word
        if word in INDUSTRY:
            yield 'industry'
            yield 'industry' + prefix
        if word.endswith(ORG_END):
            yield 'corporate' + prefix
        if word.endswith(FAMILY):
            yield 'family' + prefix
        if word.endswith(ADJECTIVE):
            yield 'adj' + prefix
        yield prefix + '$' + word[-2:]
        yield prefix + '$' + word[-3:]
        padded = '^' + word + '$'
        for i in range(len(padded) - 2):
            yield 'g:' + padded[i:i + 3]
    yield 'joint:' + pair[0][-2:] + '/' + pair[1][-2:]


def indices(pair):
    """Кодирует бинарные признаки без хранения слов в весах."""
    return sorted({crc32(name.encode()) for name in features(pair)})


def load_model():
    """Загружает компактную таблицу весов для вывода без научных библиотек."""
    model = json.loads(MODEL.read_bytes())
    weights = dict(zip(model['keys'], model['weights'], strict=True))
    return model['cut'], weights, set(model['markers'])


def supported(pair, evidence):
    """Не разрешаем отказ от маски только по созвучию с известными названиями."""
    for word in pair:
        if word in INDUSTRY or word.endswith(ORG_END) or crc32(word.encode()) in evidence:
            return True
    return False


def predict(values, weights, evidence):
    """Вычисляет логистические оценки в порядке входа. На других форматах воздерживается."""
    output = []
    for value in values:
        pair = tokens(value)
        if not pair or not supported(pair, evidence):
            output.append(0.0)
            continue
        logit = sum(weights.get(i, 0.0) for i in indices(pair))
        output.append(1.0 / (1.0 + math.exp(-logit)))
    return output


def scores(values: list[str]) -> list[float]:
    """При оценке >= CUT эксперт рекомендует отклонить кандидат PERSON."""
    return predict(values, WEIGHTS, EVIDENCE)


CUT, WEIGHTS, EVIDENCE = load_model()
