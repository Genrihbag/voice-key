import unittest
from live import clean_tail, confirmed


class CreditFilter(unittest.TestCase):
    def test_credit(self):
        for credit in ["Субтитры делал DimaTorzok", "Субтитры сделал Дима Таразок...", "Субтитры создал Dima Torzok"]:
            self.assertEqual(clean_tail(credit, False), "")
            self.assertEqual(clean_tail("Готово. "+credit+" Дальше.", False), "Готово. Дальше.")
        self.assertEqual(clean_tail("Включи субтитры для видео.", True), "Включи субтитры для видео.")
        words = "Субтитры делал Dima".split()
        self.assertEqual(confirmed([], words, words, False), [])
