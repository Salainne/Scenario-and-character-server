import asyncio
import copy
import unittest
from datetime import date
from types import SimpleNamespace
from unittest.mock import AsyncMock
from uuid import uuid4

from aiohttp import web
from aiohttp.test_utils import TestServer

from scenario_filter import FILTER_VERSION, Filter


class FilterTests(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.filter = Filter()
        self.prompt = {"systemPrompt": "Fast", "context": "Regn"}
        self.body = {
            "model": "base",
            "messages": [
                {"role": "system", "content": "Svar på dansk."},
                {"role": "user", "content": "Tidligere"},
                {"role": "assistant", "content": "Hej"},
                {"role": "user", "content": "Hvad ser du?"},
            ],
        }

    async def test_commands_short_circuit_before_prompt_and_keep_status_out_of_content(self):
        requests = []
        async def handle(request):
            requests.append((await request.json(), request.headers.get("X-Api-Key")))
            return web.json_response({"message": "Kvittering"})

        app = web.Application()
        app.router.add_post("/prefix/api/command", handle)
        self.filter._fetch = AsyncMock()
        async with TestServer(app) as server:
            self.filter.valves.api_url = str(server.make_url("/prefix/api/prompt"))
            self.filter.valves.api_key = "private"
            for text in ["/status", "/pause 2h", "/STOPAUTOMATION", "/startautomation", "/endscenario", "/help"]:
                message = {"role": "user", "id": "turn", "content": text}
                meta = {"session_id": "session", "chat_id": "chat", "user_message": message,
                        "user_message_id": "turn", "variables": {"{{USER_NAME}}": "private"}}
                body = {"messages": [message], "model": "agnes"}
                original = copy.deepcopy(body)
                emit = AsyncMock()
                with self.assertRaises(asyncio.CancelledError):
                    await self.filter.inlet(body, __metadata__=meta, __event_emitter__=emit)
                self.assertEqual(body, original)
                status, notice = [call.args[0] for call in emit.await_args_list]
                self.assertEqual(status["type"], "status")
                self.assertEqual(status["data"]["action"], "scenebook_command")
                self.assertTrue(status["data"]["done"])
                self.assertIn("Fortælleren", status["data"]["description"])
                self.assertIn("/pause" if text == "/help" else "Kvittering", status["data"]["description"])
                self.assertEqual(notice["type"], "notification")
        self.filter._fetch.assert_not_called()
        self.assertEqual([body["command"] for body, _ in requests],
                         ["/status", "/pause", "/stopautomation", "/startautomation", "/endscenario"])
        self.assertEqual(requests[1], ({"command": "/pause", "model": "agnes", "chatId": "chat",
                                        "turnId": "turn", "minutes": 120}, "private"))

    async def test_bad_commands_and_replays_never_change_a_scene_or_reach_the_model(self):
        self.filter._fetch = AsyncMock()
        emit = AsyncMock()
        meta = {"session_id": "session", "chat_id": "chat"}
        for text, extra in [
            ("/pause 0m", {}), ("/pause", {}), ("/pause 1000d", {}), ("/pause foo", {}),
            ("/status", {"chat_id": "temporary:x"}),
            ("/endscenario", {"regeneration_message_id": "old"}),
            ("/startautomation", {"assistant_message_id": "old"}),
        ]:
            with self.assertRaises(asyncio.CancelledError):
                await self.filter.inlet({"model": "agnes", "messages": [
                    {"role": "user", "content": [{"type": "text", "text": text}]}
                ]}, __metadata__={**meta, **extra}, __event_emitter__=emit)
        with self.assertRaisesRegex(ValueError, "Open WebUI"):
            await self.filter.inlet({"model": "agnes", "messages": [{"role": "user", "content": "/status"}]})
        self.filter._fetch.assert_not_called()

    async def test_unavailable_command_endpoint_never_falls_through_to_inference(self):
        async def missing(request):
            return web.json_response("Intet aktivt scenarie.", status=404)

        app = web.Application()
        app.router.add_post("/api/command", missing)
        self.filter._fetch = AsyncMock()
        async with TestServer(app) as server:
            for url, level, explanation in [
                (str(server.make_url("/api/prompt")), "warning", "Intet aktivt scenarie."),
                ("http://[invalid/api/prompt", "error", "api_url"),
            ]:
                self.filter.valves.api_url = url
                emit = AsyncMock()
                with self.assertRaises(asyncio.CancelledError):
                    await self.filter.inlet(
                        {"model": "agnes", "messages": [{"role": "user", "content": "/status"}]},
                        __metadata__={"session_id": "session", "chat_id": "chat"},
                        __event_emitter__=emit,
                    )
                notice = emit.await_args.args[0]
                self.assertEqual(notice["data"]["type"], level)
                self.assertIn(explanation, notice["data"]["content"])
        self.filter._fetch.assert_not_called()

    async def test_history_drops_standalone_commands_only_and_never_reexecutes_them(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        self.filter._command_result = AsyncMock()
        history = [
            {"role": "user", "content": "Er /status en kommando?"},
            {"role": "assistant", "content": "Ja."},
            {"role": "user", "content": "/pause 1d"},
            {"role": "assistant", "content": "", "statusHistory": [{"description": "Privat"}]},
            {"role": "user", "content": "/endscenario"},
            {"role": "user", "content": "/some_other_command"},
        ]
        result = await self.filter.inlet({"model": "agnes", "messages": history})
        self.assertEqual(result["messages"][1:3], history[:2])
        self.assertEqual(len(result["messages"]), 4)
        self.assertTrue(result["messages"][-1]["content"].startswith("/some_other_command"))
        self.filter._command_result.assert_not_awaited()

    async def test_debug_is_request_local_and_does_not_change_the_outlet_body(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        state = SimpleNamespace(state=SimpleNamespace())
        emit = AsyncMock()
        meta = {"session_id": "s", "chat_id": "chat", "message_id": "reply"}
        self.filter.valves.show_scene_debug = True
        await self.filter.inlet(self.body, __metadata__=meta, __request__=state)
        await self.filter.outlet(self.body, {**meta, "message_id": "other"}, state, emit)
        emit.assert_not_called()
        result = await self.filter.outlet(self.body, meta, state, emit)
        self.assertIs(result, self.body)
        self.assertEqual(emit.await_args.args[0]["type"], "notification")
        await self.filter.outlet(self.body, meta, state, emit)
        emit.assert_awaited_once()

    async def test_sends_only_workspace_model_and_leaves_input_intact(self):
        seen = []

        async def handle(request):
            seen.append((await request.json(), request.headers.get("X-Api-Key")))
            return web.json_response(self.prompt)

        app = web.Application()
        app.router.add_post("/api/prompt", handle)
        original = copy.deepcopy(self.body)
        async with TestServer(app) as server:
            self.filter.valves.api_url = str(server.make_url("/api/prompt"))
            self.filter.valves.api_key = "xyz"
            result = await self.filter.inlet(self.body, __model__={"id": "agnes-fyr"})

        self.assertEqual(seen, [({"model": "agnes-fyr"}, "xyz")])
        self.assertEqual(original, self.body)
        messages = result["messages"]
        self.assertEqual(messages[0]["content"], "Fast\n\nSvar på dansk.")
        self.assertEqual(messages[1:3], original["messages"][1:3])
        self.assertEqual(messages[-1]["content"], "Hvad ser du?\n\n<scene>\nRegn\n</scene>")

    async def test_multimodal_and_trailing_tool_are_preserved(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        image = {"type": "image_url", "image_url": {"url": "data:image/..."}}
        tool = {"role": "tool", "content": "Resultat"}
        user = {"role": "user", "content": [{"type": "text", "text": "Se"}, image]}
        result = await self.filter.inlet({"model": "m", "messages": [user, tool]})
        system, changed, last = result["messages"]
        self.assertEqual(system, {"role": "system", "content": "Fast"})
        self.assertEqual(changed["content"][0]["text"], "Se\n\n<scene>\nRegn\n</scene>")
        self.assertEqual(user["content"][0]["text"], "Se")
        self.assertEqual(changed["content"][1], image)
        self.assertEqual(last, tool)
        self.assertEqual(result, await self.filter.inlet(result))

    async def test_only_saved_chats_request_scene_updates(self):
        seen = []
        sources = []
        versions = []

        async def handle(request):
            seen.append(await request.json())
            sources.append(request.headers.get("X-Scenario-Chat-Source"))
            versions.append(request.headers.get("X-Scenario-Filter-Version"))
            return web.json_response(self.prompt)

        app = web.Application()
        app.router.add_post("/api/prompt", handle)
        async with TestServer(app) as server:
            self.filter.valves.api_url = str(server.make_url("/api/prompt"))
            await self.filter.inlet(self.body, __model__={"id": "Agnes"},
                                    __metadata__={"chat_id": "one", "user_id": "private",
                                                  "user_message_id": "turn", "message_id": "reply"})
            await self.filter.inlet(self.body, __chat_id__="two", __metadata__={"chat_id": "ignored"})
            self.filter.valves.scene_mode = "always"
            await self.filter.inlet({**self.body, "metadata": {"chat_id": "three"}})
            for key in ("temporary:id", "local:id", "folder:id", "channel:id", " "):
                await self.filter.inlet(self.body, __chat_id__=key, __metadata__={"user_message_id": "turn"})
        self.assertEqual(seen[:3], [{"model": "Agnes", "chatId": "one", "sceneMode": "changes", "sceneTurnId": "turn"},
                                    {"model": "base", "chatId": "two", "sceneMode": "changes"},
                                    {"model": "base", "chatId": "three", "sceneMode": "always"}])
        self.assertEqual(seen[3:], [{"model": "base"}] * 5)
        self.assertEqual(sources, ["metadata", "direct", "body-metadata", "temporary",
                                   "temporary", "folder", "channel", "missing"])
        self.assertEqual(set(versions), {FILTER_VERSION})

    async def test_real_chat_forwards_only_prompt_variables_and_normalizes_profile_date(self):
        seen = []

        async def handle(request):
            seen.append(await request.json())
            return web.json_response(self.prompt)

        app = web.Application()
        app.router.add_post("/api/prompt", handle)
        metadata = {"chat_id": "one", "variables": {
            "{{USER_NAME}}": "Åse",
            "{{USER_LOCATION}}": "Aarhus",
            "{{USER_EMAIL}}": "private@example.com",
            "{{CURRENT_DATETIME}}": "2026-12-18 09:30:15",
            "{{CURRENT_WEEKDAY}}": "Friday",
            "{{CLIPBOARD}}": "private",
        }}
        profile = {"name": "Other", "gender": "female", "date_of_birth": date(1990, 2, 3),
                   "id": "private", "info": {"token": "private"}, "valves": object()}
        async with TestServer(app) as server:
            self.filter.valves.api_url = str(server.make_url("/api/prompt"))
            await self.filter.inlet(self.body, __metadata__=metadata, __user__=profile)
            self.filter.valves.send_user_variables = False
            await self.filter.inlet(self.body, __metadata__=metadata, __user__=profile)

        clock = {"{{CURRENT_DATETIME}}": "2026-12-18 09:30:15", "{{CURRENT_WEEKDAY}}": "Friday"}
        self.assertEqual(seen[0], {"model": "base", "chatId": "one", "sceneMode": "changes", "variables": {
            **clock, "{{USER_NAME}}": "Åse", "{{USER_LOCATION}}": "Aarhus",
            "{{USER_GENDER}}": "female", "{{USER_BIRTH_DATE}}": "1990-02-03",
        }})
        self.assertEqual(seen[1], {"model": "base", "chatId": "one", "sceneMode": "changes", "variables": clock})

    async def test_partial_variables_fall_back_per_field_without_reusing_previous_values(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        body = {**self.body, "variables": {"USER_NAME": " ", "USER_LOCATION": "Unknown"},
                "metadata": {"variables": {"USER_AGE": 0, "USER_GENDER": ["invalid"]}}}
        req = SimpleNamespace(state=SimpleNamespace(metadata={"variables": {"{{CURRENT_TIME}}": "10:00:01"}}))
        await self.filter.inlet(body, __request__=req, __metadata__={"variables": None},
                                __user__={"name": "Sam", "info": {"location": "private"}})
        self.filter._fetch.assert_awaited_with("base", None, "missing", {
            "{{USER_NAME}}": "Sam", "{{CURRENT_TIME}}": "10:00:01", "{{USER_AGE}}": "0",
            "{{USER_LOCATION}}": "Unknown",
        }, None)
        await self.filter.inlet(self.body)
        self.filter._fetch.assert_awaited_with("base", None, "missing", {}, None)

    async def test_partial_metadata_does_not_hide_chat_id_from_other_sources(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        saved = uuid4()
        request = SimpleNamespace(state=SimpleNamespace(metadata={"chat_id": saved}))
        for body_fields, req, expected, source in [
            ({"metadata": {"chat_id": "other"}}, request, str(saved), "request"),
            ({"metadata": {"chatId": "abc"}}, None, "abc", "body-metadata"),
            ({"chat_id": " xyz "}, None, "xyz", "body"),
            ({"chatId": "123"}, None, "123", "body"),
            ({"metadata": "not a dictionary", "id": "message"}, None, None, "missing"),
            ({"chat_id": "not\nvalid"}, None, None, "invalid"),
        ]:
            with self.subTest(source=source, expected=expected):
                await self.filter.inlet(
                    {**self.body, **body_fields}, __request__=req, __chat_id__=" ",
                    __metadata__={"session_id": "session", "model_id": "agnes", "message_id": "msg"},
                )
                self.filter._fetch.assert_awaited_with("agnes", expected, source, {}, "msg" if expected else None)

    async def test_saved_id_is_stable_and_never_reused_by_a_temporary_chat(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        saved = str(uuid4())
        for turn in range(2):
            await self.filter.inlet(self.body, __chat_id__=saved,
                                    __metadata__={"chat_id": saved, "message_id": str(turn)})
            self.filter._fetch.assert_awaited_with("base", saved, "direct", {}, str(turn))
        for temporary in ("temporary:123", "local:old", "local"):
            await self.filter.inlet({**self.body, "chatId": saved}, __metadata__={"chat_id": temporary})
            self.filter._fetch.assert_awaited_with("base", None, "temporary", {}, None)
        await self.filter.inlet(self.body, __metadata__={"session_id": saved})
        self.filter._fetch.assert_awaited_with("base", None, "missing", {}, None)

    async def test_global_filter_can_be_limited_to_exact_model_ids_before_network_access(self):
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        self.filter.valves.model_ids = " agnes, birk, "
        for model in ("Agnes", "agnes-fyr", "unrelated"):
            result = await self.filter.inlet(self.body, __model__={"id": model}, __chat_id__="one")
            self.assertIs(result, self.body)
        await self.filter.inlet({**self.body, "metadata": {"task": "title_generation"}},
                                __model__={"id": "agnes"}, __metadata__={"chat_id": "one"})
        self.filter._fetch.assert_not_awaited()
        await self.filter.inlet(self.body, __model__={"id": "agnes"}, __chat_id__="one")
        self.filter._fetch.assert_awaited_once_with("agnes", "one", "direct", {}, None)

    async def test_unchanged_scene_preserves_system_prompt_and_leaves_user_alone(self):
        for position in ("user", "system"):
            self.filter.valves.context_position = position
            self.filter._fetch = AsyncMock(side_effect=[
                {"systemPrompt": "Fast", "context": "", "sceneRevision": "a", "sceneUpdate": "unchanged"},
                {"systemPrompt": "Fast", "context": "Ring 1 · tom", "sceneRevision": "b", "sceneUpdate": "changes"},
            ])
            user_id = uuid4()
            meta = {"chat_id": "c", "user_message": {"id": user_id}, "message_id": "reply"}
            messages = (await self.filter.inlet(self.body, __metadata__=meta))["messages"]
            self.filter._fetch.assert_awaited_once_with("base", "c", "metadata", {}, str(user_id))
            self.assertEqual(messages[0]["content"], "Fast\n\nSvar på dansk.")
            self.assertEqual(messages[1:], self.body["messages"][1:])
            messages = (await self.filter.inlet(self.body, __chat_id__="c"))["messages"]
            self.assertTrue(messages[-1 if position == "user" else 0]["content"].endswith(
                "<scene>\nRing 1 · tom\n</scene>"))

    async def test_empty_context_requires_explicit_unchanged_revision_for_saved_chat(self):
        empty = {"systemPrompt": "Fast", "context": "", "sceneUpdate": "unchanged"}
        self.filter._fetch = AsyncMock(side_effect=[empty, {**empty, "sceneRevision": "a"}])
        with self.assertLogs("scenario_filter", level="WARNING"):
            self.assertIs(self.body, await self.filter.inlet(self.body, __chat_id__="c"))
            self.assertIs(self.body, await self.filter.inlet(self.body))

    async def test_system_mode_keeps_user_text_unchanged(self):
        self.filter.valves.context_position = "system"
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        messages = (await self.filter.inlet(self.body))["messages"]
        self.assertEqual(messages[0]["content"], "Fast\n\nSvar på dansk.\n\n<scene>\nRegn\n</scene>")
        self.assertEqual(messages[1:], self.body["messages"][1:])

    async def test_character_precedes_changing_memories_and_preserves_existing_system_text(self):
        self.filter._fetch = AsyncMock(return_value={"systemPrompt": "Du er Agnes.", "context": "I fyrtårnet."})
        for memory in ("", "Et brev fra en ugle.", "En sølvring."):
            existing = f"<mem0_recalled_memories>\n{memory}\n</mem0_recalled_memories>\n\n##### Pyodide Environment"
            self.body["messages"][0]["content"] = existing
            original = copy.deepcopy(self.body)
            result = await self.filter.inlet(self.body)
            self.assertEqual(result["messages"][0]["content"], "Du er Agnes.\n\n" + existing)
            self.assertEqual(result["messages"][-1]["content"], "Hvad ser du?\n\n<scene>\nI fyrtårnet.\n</scene>")
            self.assertEqual(original, self.body)
            self.assertEqual(result, await self.filter.inlet(result))

    async def test_system_parts_keep_metadata_and_scene_follows_existing_text(self):
        self.filter.valves.context_position = "system"
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        self.body["messages"][0]["content"] = [
            {"type": "input_text", "text": "Regler", "id": "first"},
            {"type": "image_url", "image_url": {"url": "data:image/..."}},
            {"type": "text", "text": "Minder", "id": "last"},
        ]
        original = copy.deepcopy(self.body)
        result = await self.filter.inlet(self.body)
        parts = result["messages"][0]["content"]
        self.assertEqual(parts[0], {"type": "input_text", "text": "Fast\n\nRegler", "id": "first"})
        self.assertEqual(parts[1], original["messages"][0]["content"][1])
        self.assertEqual(parts[2], {"type": "text", "text": "Minder\n\n<scene>\nRegn\n</scene>", "id": "last"})
        self.assertEqual(original, self.body)
        self.assertEqual(result, await self.filter.inlet(result))

    async def test_last_keeps_previous_order_for_both_scene_positions(self):
        self.filter.valves.system_prompt_position = "last"
        self.filter._fetch = AsyncMock(return_value=self.prompt)
        for position in ("user", "system"):
            self.filter.valves.context_position = position
            result = await self.filter.inlet(self.body)
            suffix = "\n\n<scene>\nRegn\n</scene>" if position == "system" else ""
            self.assertEqual(result["messages"][0]["content"], "Svar på dansk.\n\nFast" + suffix)
            self.assertEqual(result, await self.filter.inlet(result))

    async def test_task_and_missing_user_skip_lookup(self):
        self.filter._fetch = AsyncMock()
        await self.filter.inlet(self.body, __metadata__={"task": "title_generation"})
        await self.filter.inlet({"model": "demo", "messages": []})
        self.filter._fetch.assert_not_awaited()

    async def test_unknown_model_malformed_response_and_timeout_pass_through(self):
        self.filter._fetch = AsyncMock(side_effect=[None, {"context": "partial"}, asyncio.TimeoutError()])
        self.assertIs(self.body, await self.filter.inlet(self.body))
        with self.assertLogs("scenario_filter", level="WARNING"):
            self.assertIs(self.body, await self.filter.inlet(self.body))
            self.assertIs(self.body, await self.filter.inlet(self.body))
