"""Unit tests for the parts of the sidecar that do not need the PaddleOCR model."""

from app import extract_text


class FakeResult:
    def __init__(self, texts):
        self.json = {"res": {"rec_texts": texts}}


def test_extract_text_joins_lines_from_dict_results():
    assert extract_text([{"rec_texts": ["Hallo", "Welt"]}]) == "Hallo\nWelt"


def test_extract_text_reads_result_objects_and_skips_blank_lines():
    assert extract_text([FakeResult(["Seite 1", "  ", "Ende"])]) == "Seite 1\nEnde"


def test_extract_text_handles_missing_texts():
    assert extract_text([{"rec_texts": None}, {}]) == ""
