"""Synthetic checks of the standalone package without any training archive."""
import unittest
from unittest.mock import patch
from cascade63b import ALL_MODEL, BASE, predict
from common63 import offsets
import org63


class Adapter(unittest.TestCase):
    """Check routing, offset conversion and the organization expert."""

    def test_codepoints(self):
        """Keep Python positions when a supplementary character precedes the target."""
        self.assertEqual(offsets('📌 АБ', [[3, 5]]), [(2, 4)])

    def test_organization(self):
        """Abstain on non-pairs and normalize token separators consistently."""
        self.assertEqual(org63.scores(['', 'abc', 'А Б В']), [0., 0., 0.])
        self.assertEqual(org63.scores(['Банк Партнёр']), org63.scores(['банк, партнёр']))

    def test_routes(self):
        """Run both weight packages and preserve batch order, including empty records."""
        samples = [('', False), ('📌 Синтетов, Имяр Сергеевич', False), ('Синтетов Имяр', True)]
        for options in ({}, {'model': ALL_MODEL}):
            result = predict(samples, **options)
            self.assertEqual(len(result), 3)
            self.assertEqual(result[0], [])
            self.assertEqual(result[2], [(0, len(samples[2][0]))])
            self.assertEqual(result[1], [(2, len(samples[1][0]))])

    def test_baseline(self):
        """Keep the original verifier, early gate and organization filter enabled by default."""
        with patch("cascade63b.route", return_value=([[]], set())) as route, \
                patch("cascade63b.apply_org", return_value=([[]], 0)) as org:
            records = [("", True)]
            predict(records)
            route.assert_called_once_with(records, [[]], BASE, True)
            org.assert_called_once_with(records, [[]], set())

    def test_empty_batch(self):
        """An empty batch needs no detector process."""
        self.assertEqual(predict([]), [])
