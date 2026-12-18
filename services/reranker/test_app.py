"""Unit tests for the parts of the sidecar that do not need the model."""

import pytest
from fastapi import HTTPException

from app import RerankRequest, score, sigmoid, validate


class FakeModel:
    def __init__(self, logits):
        self.logits = logits
        self.calls = []

    def rerank(self, query, passages, batch_size):
        self.calls.append((query, list(passages)))
        return iter(self.logits)


def test_sigmoid_maps_logits_to_unit_interval_without_overflow():
    assert sigmoid(0) == 0.5
    assert sigmoid(1000) == 1.0
    assert sigmoid(-1000) == 0.0
    assert 0.99 < sigmoid(5) < 1.0


def test_score_keeps_passage_order():
    model = FakeModel([3.0, -4.0])
    assert score(model, "Welche Fraktionen gibt es?", ["Fraktionen: A, B", "Kampfablauf"]) == [0.9526, 0.018]
    assert model.calls == [("Welche Fraktionen gibt es?", ["Fraktionen: A, B", "Kampfablauf"])]


def test_score_without_passages_does_not_call_the_model():
    model = FakeModel([])
    assert score(model, "Frage", []) == []
    assert model.calls == []


def test_validate_rejects_empty_query():
    with pytest.raises(HTTPException) as error:
        validate(RerankRequest(query="  ", passages=["Text"]))
    assert error.value.status_code == 400


def test_validate_cuts_overlong_passages():
    passages = validate(RerankRequest(query="Frage", passages=["x" * 10000]))
    assert len(passages[0]) == 4000
