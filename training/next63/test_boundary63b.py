"""Contract checks and descriptive calibration on the synthetic 62 panels."""

import unittest

import boundary63b as bnd

from comma62 import proposals


def _items(text, raw, votes=0):
    """Build proposal shapes without querying or writing to the archived model."""
    result = []
    for a, b, features in proposals(text, raw):
        features['reverse_votes'] = votes
        result.append((a, b, features, -0.5))
    return result


class Boundaries(unittest.TestCase):
    """Exercise raw-span protection and recovery on hand-written fixtures."""

    def test_left_guard(self):
        """Keep greetings outside an already complete name."""
        for prefix in ('Привет, ', 'Заявитель '):
            text = prefix + 'Имяр Тестов'
            raw = [(len(prefix), len(text))]
            base = [(0, len(text))]
            self.assertEqual(raw, bnd.refine(text, raw, base, _items(text, raw)))

    def test_patronymic(self):
        """A third patronymic supports surname-first attachment in either spelling."""
        for separator in (', ', ' ', ' , '):
            text = 'Синтетов' + separator + 'Имяр Тестович'
            raw = [(text.index('Имяр'), len(text))]
            full = [(0, len(text))]
            self.assertEqual(full, bnd.refine(text, raw, raw, _items(text, raw)))
            self.assertEqual(full, bnd.refine(text, raw, full, _items(text, raw)))

    def test_context_before_patronymic(self):
        """Keep a contextual title or greeting outside an existing given name and patronymic."""
        for prefix in ('Привет, ', 'Заявитель ', 'Уважаемый '):
            text = 'запись: ' + prefix + 'Имяр Тестович.'
            raw = [(text.index('Имяр'), len(text) - 1)]
            expanded = [(text.index(prefix), len(text) - 1)]
            for base in (raw, expanded):
                self.assertEqual(raw, bnd.refine(text, raw, base, _items(text, raw, 3)))

    def test_isolated_patronymic(self):
        """Retain an unfamiliar surname when a detector validates the full isolated record."""
        text = 'Тесталь, Имяр Тестович'
        raw = [(text.index('Имяр'), len(text))]
        full = [(0, len(text))]
        self.assertEqual(raw, bnd.refine(text, raw, raw, _items(text, raw)))
        self.assertEqual(full, bnd.refine(text, raw, raw, _items(text, raw, 2)))

    def test_existing_unfamiliar_surname(self):
        """Keep the old accepted interval unless its left word is a context marker."""
        text = 'запись: Тесталь Имяр Тестович.'
        raw = [(text.index('Имяр'), len(text) - 1)]
        full = [(text.index('Тесталь'), len(text) - 1)]
        self.assertEqual(full, bnd.refine(text, raw, full, _items(text, raw)))

    def test_heading(self):
        """An isolated comma heading needs support from a normalized detector pass."""
        text = '• Синтетов, Псевдоним'
        self.assertEqual([(2, len(text))], bnd.refine(text, [], [], _items(text, [], 2)))
        self.assertFalse(bnd.refine('Метка, Статус', [], [], _items('Метка, Статус', [])))

    def test_split(self):
        """Never merge two separate raw names."""
        text = 'Синтетов, Псевдоним'
        raw = [(0, 8), (10, len(text))]
        self.assertEqual(raw, bnd.refine(text, raw, raw, _items(text, raw, 3)))


    def test_wrappers(self):
        """Both labels use the same pair for each wrapper, even with no trailing text."""
        value = 'Синтетов , Имяр Тестович'
        for template in bnd._WRAPPERS:
            text = template.format(value)
            start = text.index(value)
            rows = [{'text': text, 'gold': gold} for gold in ([], [[start, start + len(value)]])]
            pairs = bnd._training_pairs(rows)
            self.assertEqual(pairs, [(('Синтетов', 'Имяр'), False), (('Синтетов', 'Имяр'), True)])

    def test_reject_misalignment(self):
        """Refuse an unknown wrapper or incorrect annotation instead of fitting a false pair."""
        with self.assertRaises(ValueError):
            bnd._extract('Неизвестно: Имяр Тестов')
        with self.assertRaises(ValueError):
            bnd._training_pairs([{'text': 'Выбрано: Имяр Тестов (архив).', 'gold': [[0, 3]]}])

if __name__ == '__main__':
    unittest.main()
