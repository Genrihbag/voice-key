import unittest
from transcript import clean_tail, confirmed, new_words


class CreditFilter(unittest.TestCase):
    def test_credit(self):
        for credit in ["Субтитры делал DimaTorzok", "Субтитры сделал Дима Таразок...", "Субтитры создал Dima Torzok"]:
            self.assertEqual(clean_tail(credit, False), "")
            self.assertEqual(clean_tail("Готово. "+credit+" Дальше.", False), "Готово. Дальше.")
        self.assertEqual(clean_tail("Включи субтитры для видео.", True), "Включи субтитры для видео.")
        words = "Субтитры делал Dima".split()
        self.assertEqual(confirmed([], words, words, False), [])

    def test_outro_requires_uncertainty(self):
        self.assertEqual(clean_tail("Готово. Спасибо за просмотр.", True), "Готово.")
        self.assertEqual(clean_tail("Спасибо за просмотр.", False), "Спасибо за просмотр.")

    def test_deliberate_repeat(self):
        self.assertEqual(new_words(["Приём."], ["приём,", "приём."]), ["приём."])

    def test_revised_prefix(self):
        self.assertIsNone(new_words(["код"], ["новый", "код"]))
        self.assertIsNone(new_words(["код"], ["код", "..."]))
        self.assertEqual(new_words("проверь мой новый код".split(), "проверить мой новый код сейчас".split()), ["сейчас"])

    def test_streaming_tail(self):
        words = "проверь этот код".split()
        sent = confirmed([], words, words, False)
        self.assertEqual(sent, words[:2])
        self.assertEqual(confirmed(sent, words, words, True), ["код"])
