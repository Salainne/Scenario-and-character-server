"""
title: Scenarier og figurer
description: Henter figur og scene fra Scenebogen og håndterer chatkommandoer som /help.
version: 0.8.0
"""

import asyncio
import logging
import re
from contextlib import asynccontextmanager
from urllib.parse import urlsplit
from collections.abc import Mapping
from datetime import date
from typing import Literal, Optional
from uuid import UUID

import aiohttp
from pydantic import BaseModel, Field

log = logging.getLogger(__name__)
FILTER_VERSION = "0.8.0"
TIME_VARIABLES = ("CURRENT_WEEKDAY", "CURRENT_DATETIME", "CURRENT_DATE", "CURRENT_TIME", "CURRENT_TIMEZONE")
USER_VARIABLES = ("USER_NAME", "USER_GENDER", "USER_BIRTH_DATE", "USER_AGE", "USER_LOCATION")


def _mapping(value):
    return value if isinstance(value, Mapping) else {}


def _prompt_variables(sources, profile, include_user):
    """Only forward supported values. Never forward the metadata or profile itself."""
    variables = {}
    names = TIME_VARIABLES + USER_VARIABLES if include_user else TIME_VARIABLES

    def add(name, value):
        key = "{{" + name + "}}"
        if isinstance(value, date):
            value = value.isoformat()
        if name == "USER_AGE" and type(value) is int:
            value = str(value)
        if isinstance(value, str) and value.strip() and len(value) <= 512:
            variables.setdefault(key, value.strip())

    for source in sources:
        fields = _mapping(source.get("variables"))
        for name in names:
            add(name, fields.get("{{" + name + "}}", fields.get(name)))

    if include_user:
        # Open WebUI 0.14.1 supplies gender and date_of_birth via __user__.
        # Respect the location sent by the chat, including "Unknown".
        profile = _mapping(profile)
        add("USER_NAME", profile.get("name"))
        add("USER_GENDER", profile.get("gender"))
        add("USER_BIRTH_DATE", profile.get("date_of_birth"))
    return variables


def _chat_identity(direct, metadata, request_metadata, body_metadata, body):
    """Use the first explicit chat identity. Never reuse a session or a message as a chat."""
    candidates = [("direct", direct)]
    for source, fields in (
        ("metadata", metadata),
        ("request", request_metadata),
        ("body-metadata", body_metadata),
        ("body", body),
    ):
        candidates.extend((source, fields.get(key)) for key in ("chat_id", "chatId"))

    missing = "missing"
    for source, value in candidates:
        if value is None:
            continue
        if isinstance(value, UUID):
            value = str(value)
        if not isinstance(value, str):
            missing = "invalid"
            continue
        value = value.strip()
        if not value:
            continue
        # An explicitly non-saved chat must not fall through to another ID in the body.
        if value in ("local", "temporary") or value.startswith(("temporary:", "local:")):
            return None, "temporary"
        if value.startswith(("channel:", "folder:")):
            return None, "channel" if value.startswith("channel:") else "folder"
        if len(value) > 200 or not value.isprintable():
            return None, "invalid"
        return value, source
    return None, missing


def _turn_id(sources, user_message):
    """Prefer the original user turn so a regenerated answer gets the same scene update."""
    candidates = [source.get("user_message_id") for source in sources]
    candidates.extend(_mapping(source.get("user_message")).get("id") for source in sources)
    candidates.append(user_message.get("id"))
    candidates.extend(source.get("message_id") for source in sources)
    for value in candidates:
        if isinstance(value, UUID):
            return str(value)
        if isinstance(value, str) and value.strip() and len(value) <= 200 and value.isprintable():
            return value.strip()
    return None


def _add_text(message: dict, addition: str, *, first: bool = False) -> dict:
    """Copy only the changed message and text part, keeping attachments intact."""
    content = message.get("content")
    if isinstance(content, list):
        parts = list(content)
        indices = range(len(parts))
        for i in indices if first else reversed(indices):
            part = parts[i]
            if isinstance(part, dict) and part.get("type") in ("text", "input_text"):
                parts[i] = {**part, "text": _join(part.get("text"), addition, first=first)}
                break
        else:
            parts.insert(0 if first else len(parts), {"type": "text", "text": addition})
        return {**message, "content": parts}
    return {**message, "content": _join(content, addition, first=first)}


def _join(text: Optional[str], addition: str, *, first: bool = False) -> str:
    if not text or text == addition:
        return addition
    if first:
        prefix = addition + "\n\n"
        return text if text.startswith(prefix) else prefix + text
    suffix = "\n\n" + addition
    return text if text.endswith(suffix) else text + suffix


_HELP = (
    "/status viser figur og opfølgning · /pause 2h eller /pause 30m sætter opfølgning på pause · "
    "/stopautomation slår opfølgning fra · /startautomation slår den til igen · "
    "/endscenario arkiverer scenariet · /help viser denne hjælp."
)
_COMMAND = re.compile(r"/(?:status|help|startautomation|stopautomation|endscenario|pause(?:[ \t]+[^\r\n]*)?)", re.I)


def _command(message):
    """Only a standalone user command, never an attachment, quotation or tool result."""
    if message.get("role") != "user" or message.get("files"):
        return None
    content = message.get("content")
    if isinstance(content, list) and len(content) == 1:
        part = _mapping(content[0])
        if part.get("type") in ("text", "input_text"):
            content = part.get("text")
    if not isinstance(content, str):
        return None
    text = content.strip()
    return text.lower() if _COMMAND.fullmatch(text) else None


def _dialogue(messages):
    """Open WebUI may replay the command alone, or with an empty assistant placeholder."""
    result = []
    after_command = False
    for message in messages:
        if _command(message):
            after_command = True
            continue
        if not (after_command and message.get("role") == "assistant" and not message.get("content")
                and not message.get("tool_calls") and not message.get("output")):
            result.append(message)
        after_command = False
    return result


async def _emit(emitter, kind, data):
    try:
        await emitter({"type": kind, "data": data})
    except Exception as error:
        log.warning("Scenebogens hændelse kunne ikke vises (%s).", type(error).__name__)


class Filter:
    class Valves(BaseModel):
        priority: int = Field(
            default=10,
            description="Lavere tal kører først i Open WebUI. Vælg et højere tal end et filter, der indsætter minder øverst.",
        )
        api_url: str = Field(
            default="http://127.0.0.1:5188/api/prompt",
            description="Hele adressen set fra Open WebUI-serveren.",
        )
        api_key: str = Field(default="", description="Samme nøgle som Scenario__ApiKey.")
        model_ids: str = Field(
            default="",
            description="Kun disse model-id'er, adskilt med komma, fx agnes,birk. Tomt felt tillader alle.",
        )
        send_user_variables: bool = Field(
            default=True,
            description="Send navn, køn, fødselsdato, alder og placering til ScenarioServer, når de er tilgængelige.",
        )
        timeout_seconds: float = Field(default=1.0, gt=0, le=30)
        show_scene_debug: bool = Field(
            default=False,
            description="Vis en kort notifikation med model, figur, scenarie, ændring og chat-id efter et svar.",
        )
        system_prompt_position: Literal["first", "last"] = Field(
            default="first",
            description="Placér figurens faste tekst før eller efter eksisterende tekst i første systembesked.",
        )
        scene_mode: Literal["changes", "always"] = Field(
            default="changes",
            description="Gemte chats får hele scenen ved start og så kun ændringer (changes) eller hele scenen hver gang (always).",
        )
        context_position: Literal["user", "system"] = Field(
            default="user",
            description="Sæt scenen sidst i den seneste brugerbesked eller i systemprompten.",
        )

    def __init__(self):
        self.valves = self.Valves()

    @asynccontextmanager
    async def _post(self, url, payload, source):
        headers = {
            "X-Scenario-Chat-Source": source,
            "X-Scenario-Filter-Version": FILTER_VERSION,
        }
        if self.valves.api_key:
            headers["X-Api-Key"] = self.valves.api_key
        timeout = aiohttp.ClientTimeout(total=self.valves.timeout_seconds)
        async with aiohttp.ClientSession(timeout=timeout) as client:
            async with client.post(
                url,
                json=payload,
                headers=headers,
                allow_redirects=False,
            ) as response:
                yield response

    async def _command_result(self, text, model, chat_id, source, turn_id):
        if text == "/help":
            return _HELP, "info"
        if not chat_id:
            return "Åbn en gemt chat med et aktivt scenarie for at bruge kommandoen.", "warning"

        payload = {"command": text, "chatId": chat_id, "model": model}
        if turn_id:
            payload["turnId"] = turn_id
        if text.startswith("/pause"):
            match = re.fullmatch(r"/pause[ \t]+([0-9]{1,6})[ \t]*([mhd])", text)
            minutes = int(match[1]) * {"m": 1, "h": 60, "d": 1440}[match[2]] if match else 0
            if not 1 <= minutes <= 365 * 1440:
                return "Brug fx /pause 30m, /pause 2h eller /pause 1d. Vælg mellem 1 minut og 365 dage.", "warning"
            payload.update(command="/pause", minutes=minutes)
        # Reuse the configured origin, reverse proxy prefix and prompt key.
        try:
            url = urlsplit(self.valves.api_url)
        except ValueError:
            return "Kontrollér api_url. Adressen er ugyldig.", "error"
        path = url.path.rstrip("/")
        if not path.endswith("/prompt"):
            return "Kontrollér api_url. Adressen skal slutte med /prompt.", "error"
        endpoint = url._replace(path=path[:-len("prompt")] + "command").geturl()
        try:
            async with self._post(endpoint, payload, source) as response:
                if response.status in (400, 404, 409):
                    reason = await response.json()
                    if isinstance(reason, str):
                        return reason, "warning"
                if response.status != 200:
                    return f"Scenebogen afviste kommandoen (HTTP {response.status}).", "error"
                message = _mapping(await response.json()).get("message")
                if isinstance(message, str) and message.strip():
                    return message, "success"
        except (aiohttp.ClientError, asyncio.TimeoutError, ValueError):
            pass
        return "Kommandoen kunne ikke bekræftes. Kontrollér scenariet i Scenebogen.", "error"

    async def _respond(self, emitter, interactive, message, level):
        # 0.14.1 stores statusHistory separately from content. Its cancellation handler
        # closes the pending reply without generating an answer or creating an error bubble.
        label = "Fortælleren · " + message
        if emitter and interactive:
            await _emit(emitter, "status", {
                "action": "scenebook_command", "description": label, "done": True,
            })
            await _emit(emitter, "notification", {"type": level, "content": label})
            raise asyncio.CancelledError()
        # A synchronous API request has no interactive run to cancel. Never fall through to inference.
        raise ValueError(label)

    async def _fetch(self, model: str, chat_id: Optional[str], source: str, variables: dict,
                     turn_id: Optional[str] = None) -> Optional[dict]:
        payload = {"model": model}
        if chat_id:
            payload["chatId"] = chat_id
            payload["sceneMode"] = self.valves.scene_mode
            if turn_id:
                payload["sceneTurnId"] = turn_id
        if variables:
            payload["variables"] = variables
        async with self._post(self.valves.api_url, payload, source) as response:
            if response.status == 404:
                return None
            if response.status != 200:
                log.warning("ScenarioServer svarede med HTTP %s.", response.status)
                return None
            return await response.json()

    async def inlet(
        self,
        body: dict,
        __model__: Optional[dict] = None,
        __metadata__: Optional[dict] = None,
        __chat_id__: Optional[str] = None,
        __request__=None,
        __event_emitter__=None,
        __user__: Optional[dict] = None,
    ) -> dict:
        metadata = _mapping(__metadata__)
        state = getattr(__request__, "state", None)
        request_metadata = _mapping(getattr(state, "metadata", None))
        body_metadata = _mapping(body.get("metadata"))
        sources = (metadata, request_metadata, body_metadata)
        # The admin writing assistant drafts text outside a role-playing chat.
        if any(_mapping(fields.get("variables")).get("{{SCENEBOOK_WRITING}}") == "1"
               for fields in (*sources, body)):
            return body
        if any(fields.get("task") for fields in sources):
            return body

        model = (
            _mapping(__model__).get("id")
            or next((fields["model_id"] for fields in sources if fields.get("model_id")), None)
            or body.get("model")
        )
        allowed = {item.strip() for item in self.valves.model_ids.split(",") if item.strip()}
        if not isinstance(model, str) or not model or (allowed and model not in allowed):
            return body

        messages = list(body.get("messages") or [])
        if not messages:
            return body

        chat_id, source = _chat_identity(__chat_id__, metadata, request_metadata, body_metadata, body)
        original = _mapping(metadata.get("user_message"))
        latest = messages[-1]
        text = _command(latest)
        # Prefer the user's submitted text if an earlier filter already added context.
        if latest.get("role") == "user" and "content" in original:
            text = _command({"role": "user", **original})
        if text:
            interactive = bool(metadata.get("session_id") and metadata.get("chat_id"))
            replay = (metadata.get("assistant_message_id") or metadata.get("regeneration_message_id")
                      or metadata.get("tool_approval_resume") or metadata.get("internal")
                      or (latest.get("id") and metadata.get("user_message_id")
                          and latest["id"] != metadata["user_message_id"]))
            if replay:
                message, level = "Send kommandoen som en ny besked for at bruge den igen.", "info"
            elif not interactive or not __event_emitter__:
                message, level = "Brug kommandoer i en åben Open WebUI-chat.", "warning"
            else:
                turn_id = _turn_id((*sources, body), latest)
                message, level = await self._command_result(text, model, chat_id, source, turn_id)
            await self._respond(__event_emitter__, interactive, message, level)

        dialogue = _dialogue(messages)
        if len(dialogue) != len(messages):
            messages = dialogue
            body = {**body, "messages": messages}
        user = next(
            (i for i in reversed(range(len(messages))) if messages[i].get("role") == "user"),
            None,
        )
        if user is None:
            return body

        variables = _prompt_variables((*sources, body), __user__, self.valves.send_user_variables)
        turn_id = _turn_id((*sources, body), messages[user]) if chat_id else None
        try:
            prompt = await self._fetch(model, chat_id, source, variables, turn_id)
        except (aiohttp.ClientError, asyncio.TimeoutError, ValueError) as error:
            log.warning("ScenarioServer kunne ikke bruges (%s).", type(error).__name__)
            return body

        if prompt is None:
            return body
        fields = _mapping(prompt)
        fixed = fields.get("systemPrompt")
        context = fields.get("context")
        unchanged = (
            chat_id and self.valves.scene_mode == "changes" and fields.get("sceneUpdate") == "unchanged"
            and isinstance(fields.get("sceneRevision"), str) and fields["sceneRevision"].strip()
        )
        if not (
            isinstance(fixed, str) and fixed.strip() and isinstance(context, str)
            and (context.strip() or (unchanged and context == ""))
        ):
            log.warning("ScenarioServer returnerede et ugyldigt svar.")
            return body

        scene = "<scene>\n" + context + "\n</scene>" if context else None
        if scene and self.valves.context_position == "user":
            messages[user] = _add_text(messages[user], scene)
            scene = None

        # Keep a system scene at the end. In legacy mode the character and scene
        # are one suffix so reapplying this filter does not duplicate either one.
        first = self.valves.system_prompt_position == "first"
        if scene and not first:
            fixed = _join(fixed, scene)
            scene = None

        system = next((i for i, msg in enumerate(messages) if msg.get("role") == "system"), None)
        if system is None:
            system = 0
            messages.insert(system, {"role": "system", "content": ""})
        messages[system] = _add_text(messages[system], fixed, first=first)
        if scene:
            messages[system] = _add_text(messages[system], scene)
        if self.valves.show_scene_debug and state is not None and metadata.get("session_id"):
            # Keep diagnostics on this request only, separate from the model payload and the chat.
            key = metadata.get("message_id")
            if key:
                if not hasattr(state, "scenebook_debug"):
                    state.scenebook_debug = {}
                state.scenebook_debug[key] = " · ".join(str(value) for value in (
                    "Scenebogen", model, fields.get("character"), fields.get("scenario"),
                    fields.get("sceneUpdate"), chat_id,
                ) if value)
        return {**body, "messages": messages}

    async def outlet(self, body: dict, __metadata__: Optional[dict] = None,
                     __request__=None, __event_emitter__=None) -> dict:
        if self.valves.show_scene_debug and __event_emitter__:
            state = getattr(__request__, "state", None)
            diagnostics = getattr(state, "scenebook_debug", {})
            key = _mapping(__metadata__).get("message_id") or body.get("id")
            message = diagnostics.pop(key, None)
            if message:
                await _emit(__event_emitter__, "notification", {"type": "info", "content": message})
        return body
