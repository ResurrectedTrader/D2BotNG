import { create } from "@bufbuild/protobuf";
import { beforeEach, describe, expect, it } from "vitest";
import {
  EventSchema,
  MessageSchema,
  ServerInfoSchema,
  type Event,
} from "@/generated/events_pb";
import { useEventStore } from "./event-store";

function serverInfo(): Event {
  return create(EventSchema, {
    event: {
      case: "serverInfo",
      value: create(ServerInfoSchema, { version: "1.0.0" }),
    },
  });
}

function message(source: string, content: string): Event {
  return create(EventSchema, {
    event: {
      case: "message",
      value: create(MessageSchema, { source, content }),
    },
  });
}

/** What the server sends at the start of every connection. */
function connection(history: Event[]): Event[] {
  return [serverInfo(), ...history];
}

function contents(source?: string) {
  const state = useEventStore.getState();
  const list =
    source === undefined
      ? state.messages
      : (state.messagesBySource.get(source) ?? []);
  return list.map((m) => m.content);
}

describe("event store console history", () => {
  beforeEach(() => {
    useEventStore.getState().reset();
  });

  it("does not duplicate the history the server replays on reconnect", () => {
    const history = [message("Bot1", "one"), message("Manager", "two")];
    const { handleEvents } = useEventStore.getState();

    handleEvents(connection(history));
    handleEvents([message("Bot1", "three")]);

    // Reconnect: the server replays everything it holds, live line included.
    handleEvents(connection([...history, message("Bot1", "three")]));

    expect(contents()).toEqual(["one", "two", "three"]);
    expect(contents("Bot1")).toEqual(["one", "three"]);
    expect(contents("Manager")).toEqual(["two"]);
  });

  it("keeps history replayed in separate batches after ServerInfo", () => {
    const { handleEvents } = useEventStore.getState();

    handleEvents(connection([message("Bot1", "old")]));
    handleEvents([serverInfo()]);
    handleEvents([message("Bot1", "old")]);
    handleEvents([message("Bot1", "new")]);

    expect(contents("Bot1")).toEqual(["old", "new"]);
  });
});
