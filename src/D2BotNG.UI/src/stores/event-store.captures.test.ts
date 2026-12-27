import { create } from "@bufbuild/protobuf";
import { timestampFromMs } from "@bufbuild/protobuf/wkt";
import { beforeEach, describe, expect, it } from "vitest";
import {
  CharacterKeySchema,
  CharacterSummarySchema,
  type CharacterKey,
} from "@/generated/captures_pb";
import {
  CapturesSnapshotSchema,
  EventSchema,
  type Event,
} from "@/generated/events_pb";
import { captureMapKey, useEventStore } from "./event-store";

const sorc = create(CharacterKeySchema, { profile: "Bot1", name: "Sorc" });
const mule = create(CharacterKeySchema, { profile: "Mules", name: "Mule1" });

function summary(key: CharacterKey, level: number, updatedMs: number) {
  return create(CharacterSummarySchema, {
    key,
    level,
    updatedAt: timestampFromMs(updatedMs),
  });
}

function snapshot(...characters: ReturnType<typeof summary>[]): Event {
  return create(EventSchema, {
    event: {
      case: "capturesSnapshot",
      value: create(CapturesSnapshotSchema, { characters }),
    },
  });
}

function revision(key: CharacterKey): number {
  return useEventStore.getState().captureRevisions.get(captureMapKey(key)) ?? 0;
}

describe("event store capture revisions", () => {
  beforeEach(() => {
    useEventStore.getState().reset();
  });

  it("bumps a held capture that changed while disconnected", () => {
    const { handleEvents } = useEventStore.getState();
    handleEvents([snapshot(summary(sorc, 80, 1000), summary(mule, 10, 1000))]);

    // Reconnect: the sorceress played on meanwhile, the mule did not.
    handleEvents([snapshot(summary(sorc, 81, 5000), summary(mule, 10, 1000))]);

    expect(revision(sorc)).toBe(1);
    expect(revision(mule)).toBe(0);
  });

  it("does not bump captures on the first snapshot", () => {
    useEventStore
      .getState()
      .handleEvents([snapshot(summary(sorc, 80, 1000), summary(mule, 1, 1))]);

    expect(revision(sorc)).toBe(0);
    expect(revision(mule)).toBe(0);
  });
});
