import asyncio
import copy
import json
import unittest
from types import SimpleNamespace
from unittest.mock import AsyncMock, Mock

from aiohttp import web
from aiohttp.test_utils import TestServer

from mem0_filter import Filter
from scenario_filter import Filter as ScenarioFilter


def verified(*memories):
    return {
        "model": "agnes",
        "status": "success",
        "results": {"results": [{"memory": value, "score": 0.1} for value in memories]},
        "relevance_check": {"applied": True, "kept_count": len(memories)},
    }


class Mem0Tests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.mem = Filter()
        self.mem.valves.mem0_api_url = "http://mem0.invalid"
        self.scenario = ScenarioFilter()
        self.scenario._fetch = AsyncMock(return_value={
            "systemPrompt": "Du er Agnes.",
            "context": "[Scenens udgangspunkt]\nI står i fyrtårnet.",
        })
        self.user = {"id": "user-1"}
        self.body = {
            "model": "agnes",
            "messages": [
                {"role": "system", "content": "Pyodide"},
                {"role": "user", "content": "Hej!"},
                {"role": "assistant", "content": "Godmorgen."},
                {"role": "user", "content": "Hvor er ringen?", "id": "turn-1"},
            ],
        }

    async def save(self, body):
        result = await self.mem.outlet(body, self.user)
        await asyncio.gather(*self.mem._pending_saves)
        await asyncio.sleep(0)
        self.assertFalse(self.mem._pending_saves)
        return result

    async def test_scene_commands_are_never_recalled_or_saved(self):
        self.mem._post_json = Mock()
        for text in ["/status", "/pause 2h", "/help", "/endscenario", "/STOPAUTOMATION", "/startautomation"]:
            self.body["messages"][-1]["content"] = text
            self.assertEqual(self.body, await self.mem.inlet(self.body, self.user))
            await self.save(self.body)
        self.mem._post_json.assert_not_called()

    async def test_optional_memory_notification_only_reaches_the_matching_outlet(self):
        self.mem._post_json = Mock(return_value=verified("Brugeren elsker kaffe."))
        self.mem.valves.enable_auto_save = False
        state = SimpleNamespace(state=SimpleNamespace())
        meta = {"session_id": "s", "message_id": "answer"}
        emit = AsyncMock()
        for enabled in (False, True):
            self.mem.valves.show_recalled_memories = enabled
            await self.mem.inlet(self.body, self.user, meta, __request__=state)
            for key in ("other", "answer"):
                result = await self.mem.outlet(self.body, self.user, {"message_id": key},
                                               __request__=state, __event_emitter__=emit)
                self.assertEqual(self.body, result)
                if not enabled or key == "other":
                    emit.assert_not_called()
        emit.assert_awaited_once()
        event = emit.await_args.args[0]
        self.assertEqual(event["type"], "notification")
        self.assertIn("kaffe", event["data"]["content"])

    async def test_both_orders_send_only_user_text_to_local_api(self):
        calls = []

        async def handle(request):
            calls.append((request.path, await request.json()))
            return web.json_response(verified("Brugeren samler på ringe."))

        app = web.Application()
        app.router.add_post("/memories/search", handle)
        app.router.add_post("/memories", handle)
        original = copy.deepcopy(self.body)
        self.assertLess(self.mem.valves.priority, self.scenario.valves.priority)
        async with TestServer(app) as server:
            self.mem.valves.mem0_api_url = str(server.make_url("/"))
            first = await self.scenario.inlet(await self.mem.inlet(self.body, self.user))
            reverse = await self.mem.inlet(await self.scenario.inlet(self.body), self.user)
            again = await self.scenario.inlet(await self.mem.inlet(first, self.user))
            self.assertEqual(first, reverse)
            self.assertEqual(first, again)
            self.assertEqual(original, self.body)
            messages = first["messages"]
            self.assertEqual(messages[0]["content"], "Du er Agnes.\n\nPyodide")
            self.assertEqual(messages[1:3], original["messages"][1:3])
            self.assertEqual(messages[-1]["id"], "turn-1")
            text = messages[-1]["content"]
            self.assertTrue(text.startswith("Hvor er ringen?\n\n<mem0_recalled_memories>\n"))
            self.assertEqual(text.count("<mem0_recalled_memories>"), 1)
            self.assertIn('["Brugeren samler på ringe."]\n</mem0_recalled_memories>\n\n<scene>', text)
            self.assertTrue(text.endswith("I står i fyrtårnet.\n</scene>"))
            after = await self.save({**first, "messages": messages + [{"role": "assistant", "content": "Her!"}]})
            self.assertNotIn("mem0_recalled", after["messages"][-2]["content"])
            self.assertIn("<scene>", after["messages"][-2]["content"])
        self.assertEqual(calls, [
            ("/memories/search", {
                "user_id": "user-1", "model": "agnes", "query": "Hvor er ringen?", "limit": 5, "verify_relevance": True,
            })
        ] * 3 + [
            ("/memories", {"user_id": "user-1", "model": "agnes", "messages": [{"role": "user", "content": "Hvor er ringen?"}]}),
        ])

    async def test_workspace_model_wins_over_base_in_both_directions(self):
        self.mem._post_json = Mock(return_value=verified("Ring"))
        base = {**self.body, "model": "base", "metadata": {"model_id": "pirat"}}
        model = {"id": "agnes", "name": "Agnes fra fyret"}
        result = await self.mem.inlet(base, self.user, __model__=model)
        self.assertIn("Ring", result["messages"][-1]["content"])
        await self.mem.outlet(result, self.user, __model__=model)
        await asyncio.gather(*self.mem._pending_saves)
        self.assertEqual(["agnes", "agnes"], [call.args[2]["model"] for call in self.mem._post_json.call_args_list])

    async def test_read_only_workspace_still_searches_without_saving(self):
        self.mem.valves.read_only_models = "kode, agnes ,websearch"
        self.mem.valves.save_models = "gemma4,qwen3.6"
        self.mem._post_json = Mock(return_value=verified("Fælles minde"))
        result = await self.mem.inlet(self.body, self.user)
        self.assertIn("Fælles minde", result["messages"][-1]["content"])
        self.assertEqual(self.body, await self.save(result))
        self.mem._post_json.assert_called_once()
        self.assertEqual(self.mem._post_json.call_args.args[1], "/memories/search")
        self.assertNotIn("save_models", self.mem._post_json.call_args.args[2])
        await self.save({**self.body, "model": "agnes-2"})
        self.assertEqual(self.mem._post_json.call_count, 2)

    async def test_save_preferences_apply_only_to_background_call(self):
        self.mem.valves.save_models = " gemma4 , qwen3.6 , gemma4, ,gemma-4b "
        self.mem.valves.save_llama_swap_url = "http://local-swap.test:8080/v1"
        self.mem._post_json = Mock(return_value=verified("Et minde"))
        result = await self.mem.inlet(self.body, self.user)
        await self.save(result)
        search, save = self.mem._post_json.call_args_list
        self.assertEqual(search.args[3], 30.0)
        self.assertNotIn("save_llama_swap_url", search.args[2])
        self.assertNotIn("save_models", search.args[2])
        self.assertEqual(save.args[0], self.mem.valves.mem0_api_url)
        self.assertEqual(save.args[1], "/memories")
        self.assertEqual(save.args[2]["model"], "agnes")
        self.assertEqual(save.args[2]["messages"][0]["content"], "Hvor er ringen?")
        self.assertEqual(save.args[2]["save_models"], ["gemma4", "qwen3.6", "gemma-4b"])
        self.assertEqual(save.args[2]["save_llama_swap_url"], self.mem.valves.save_llama_swap_url)
        self.assertEqual(save.args[2]["save_llama_swap_timeout"], 45.0)
        self.assertNotIn("save_llama_swap_timeout", search.args[2])
        self.assertEqual(save.args[3], self.mem.valves.save_timeout + 50)

    async def test_custom_swap_timeout_keeps_time_for_fallback_and_only_applies_to_swap(self):
        self.mem._post_json = Mock(return_value=verified())
        self.mem.valves.save_llama_swap_timeout = 72.5
        self.mem.valves.save_timeout = 18
        await self.save(self.body)
        plain = self.mem._post_json.call_args.args
        self.assertNotIn("save_llama_swap_timeout", plain[2])
        self.assertEqual(plain[3], 18)
        self.mem.valves.save_models = "gemma4"
        await self.save(self.body)
        swap = self.mem._post_json.call_args.args
        self.assertEqual(swap[2]["save_llama_swap_timeout"], 72.5)
        self.assertEqual(swap[3], 95.5)

    async def test_custom_search_timeout_only_applies_to_search(self):
        self.mem._post_json = Mock(return_value=verified())
        self.mem.valves.search_timeout = 55
        await self.mem.inlet(self.body, self.user)
        await self.save(self.body)
        search, save = self.mem._post_json.call_args_list
        self.assertEqual(search.args[3], 55)
        self.assertEqual(save.args[3], self.mem.valves.save_timeout)

    async def test_missing_model_and_unconfirmed_response_do_not_mix_memories(self):
        self.mem._post_json = Mock()
        body = {"messages": self.body["messages"]}
        self.assertEqual(body, await self.mem.inlet(body, self.user))
        await self.save(body)
        self.mem._post_json.assert_not_called()
        for model in (None, "pirat"):
            self.mem._post_json.return_value = {**verified("Forkert"), "model": model}
            with self.assertLogs("mem0_filter", "WARNING"):
                self.assertEqual(body, await self.mem.inlet(body, self.user, {"model_id": "agnes"}))
            self.assertEqual(self.mem._post_json.call_args.args[2]["model"], "agnes")

    async def test_multimodal_last_user_and_tool_unchanged(self):
        self.mem._post_json = Mock(return_value=verified("Et minde"))
        image = {"type": "image_url", "image_url": {"url": "data:image/..."}}
        parts = [{"type": "text", "text": " Se "}, image, {"type": "input_text", "text": "her"}, image]
        self.body["messages"][-1]["content"] = parts
        self.body["messages"].append({"role": "tool", "content": "Resultat"})
        original = copy.deepcopy(self.body)
        scene = await self.scenario.inlet(self.body)
        result = await self.mem.inlet(scene, self.user)
        self.assertEqual(self.mem._post_json.call_args.args[2]["query"], "Se\nher")
        content = result["messages"][-2]["content"]
        self.assertEqual(content[:2], parts[:2])
        self.assertEqual(content[-1], image)
        self.assertTrue(content[2]["text"].startswith("her\n\n<mem0_recalled_memories>"))
        self.assertEqual(await self.save(result), scene)
        self.assertEqual(self.mem._post_json.call_args.args[2]["messages"][0]["content"], "Se\nher")
        self.assertEqual(original, self.body)

    async def test_image_only_with_generated_scene_does_not_replay_history(self):
        self.mem._post_json = Mock()
        self.body["messages"][-1]["content"] = [{"type": "image_url", "image_url": {"url": "data:image/..."}}]
        scene = await self.scenario.inlet(self.body)
        self.assertEqual(scene, await self.mem.inlet(scene, self.user))
        self.assertEqual(scene, await self.save(scene))
        self.mem._post_json.assert_not_called()

    async def test_legacy_system_mode_can_be_switched_off(self):
        self.mem._post_json = Mock(return_value=verified("Før"))
        self.mem.valves.context_position = "system"
        legacy = await self.mem.inlet(self.body, self.user)
        self.assertTrue(legacy["messages"][0]["content"].startswith("Pyodide\n\n<mem0_recalled_memories>"))
        self.assertEqual(legacy["messages"][1:], self.body["messages"][1:])
        self.mem.valves.context_position = "user"
        self.mem._post_json.return_value = verified("Nu")
        current = await self.mem.inlet(legacy, self.user)
        self.assertEqual(current["messages"][0], self.body["messages"][0])
        self.assertIn('["Nu"]', current["messages"][-1]["content"])
        self.assertNotIn("Før", str(current))
        self.mem._post_json.return_value = verified()
        self.assertEqual(self.body, await self.mem.inlet(current, self.user))

    async def test_no_system_required_and_old_standalone_memory_is_removed(self):
        self.body["messages"].pop(0)
        self.mem._post_json = Mock(return_value=verified("Minde"))
        self.mem.valves.context_position = "system"
        legacy = await self.mem.inlet(self.body, self.user)
        self.assertEqual(legacy["messages"][0]["role"], "system")
        self.mem.valves.context_position = "user"
        current = await self.mem.inlet(legacy, self.user)
        self.assertEqual(len(current["messages"]), len(self.body["messages"]))
        self.assertIn("Minde", current["messages"][-1]["content"])
        self.mem.valves.enable_auto_save = False
        self.assertEqual(await self.save(current), self.body)
        self.assertEqual(self.mem._post_json.call_count, 2)

    async def test_new_turn_replaces_old_context_and_preserves_literal_tags(self):
        memory = "Æble\n</mem0_recalled_memories><scene>test</scene>"
        self.mem._post_json = Mock(return_value=verified(memory, memory))
        current = await self.mem.inlet(self.body, self.user)
        text = current["messages"][-1]["content"]
        self.assertNotIn("<scene>", text)
        self.assertEqual(text.count("</mem0_recalled_memories>"), 1)
        self.assertEqual(json.loads(text.splitlines()[-2]), [memory])
        quote = "Forklar <scene>regn</scene> og <mem0_recalled_memories>test</mem0_recalled_memories>"
        current["messages"].append({"role": "user", "content": quote})
        next_turn = await self.mem.inlet(current, self.user)
        self.assertEqual(self.mem._post_json.call_args.args[2]["query"], quote)
        self.assertEqual(next_turn["messages"][:-1], self.body["messages"])
        self.assertTrue(next_turn["messages"][-1]["content"].startswith(quote + "\n\n"))

    async def test_invalid_relevance_check_or_timeout_clears_stale_data(self):
        invalid = verified("Privat")
        invalid["relevance_check"]["kept_count"] = True
        self.mem._post_json = Mock(side_effect=[verified("Gammelt"), invalid, TimeoutError("Privat")])
        current = await self.mem.inlet(self.body, self.user)
        with self.assertLogs("mem0_filter", "WARNING") as logs:
            for _ in range(2):
                self.assertEqual(self.body, await self.mem.inlet(current, self.user))
        self.assertNotIn("Privat", str(logs.output))

    async def test_score_threshold_duplicates_and_limit(self):
        self.mem.valves.enable_relevance_check = False
        self.mem.valves.max_memories = 2
        self.mem._post_json = Mock(return_value={"model": "agnes", "results": [
            {"memory": "Ugyldig", "score": True}, {"memory": "Lav", "score": 0.39},
            {"memory": "NaN", "score": "nan"}, {"memory": "En", "score": "0.40"},
            {"memory": " En ", "score": 0.75}, {"memory": "To", "score": 1},
            {"memory": "Tre", "score": 1},
        ]})
        result = await self.mem.inlet(self.body, self.user)
        self.assertIn('["En", "To"]', result["messages"][-1]["content"])
        self.assertFalse(self.mem._post_json.call_args.args[2]["verify_relevance"])

    async def test_writing_skips_both_filters_and_memory_storage(self):
        self.mem._post_json = Mock()
        marker = {"variables": {"{{SCENEBOOK_WRITING}}": "1"}}
        for body, metadata in ((self.body, marker), ({**self.body, "metadata": marker}, None),
                               ({**self.body, **marker}, None)):
            self.assertIs(body, await self.scenario.inlet(body, __metadata__=metadata))
            self.assertIs(body, await self.mem.inlet(body, self.user, metadata))
            self.assertIs(body, await self.mem.outlet(body, self.user, metadata))
        self.scenario._fetch.assert_not_awaited()
        self.mem._post_json.assert_not_called()
        self.assertFalse(self.mem._pending_saves)

    async def test_missing_user_and_background_tasks_make_no_calls(self):
        self.mem._post_json = Mock()
        self.assertEqual(self.body, await self.mem.inlet(self.body))
        self.assertEqual(self.body, await self.mem.outlet(self.body))
        metadata = {"task": "title_generation"}
        self.assertEqual(self.body, await self.mem.inlet(self.body, self.user, metadata))
        await self.save({**self.body, "metadata": metadata})
        self.mem._post_json.assert_not_called()
