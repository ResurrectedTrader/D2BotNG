import { describe, expect, it, vi } from "vitest";
import { fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { create } from "@bufbuild/protobuf";
import { CharacterSummarySchema } from "@/generated/captures_pb";
import { captureClient } from "@/lib/grpc-client";
import { captureMapKey, useEventStore } from "@/stores/event-store";
import { CharacterViewer } from "./CharacterViewer";

// jsdom has no matchMedia, and a hook module reads it on import.
vi.hoisted(() => {
  window.matchMedia = ((media: string) => ({
    matches: false,
    media,
    addEventListener: () => {},
    removeEventListener: () => {},
  })) as unknown as typeof window.matchMedia;
});

vi.mock("@/hooks/useToolkit", () => ({ useToolkit: () => null }));
vi.mock("@/lib/grpc-client", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/lib/grpc-client")>()),
  captureClient: { getCharacter: vi.fn() },
}));

const getCharacter = vi.mocked(captureClient.getCharacter);

describe("the character viewer", () => {
  it("says when a capture cannot be read, and reads it again on request", async () => {
    const summary = create(CharacterSummarySchema, {
      key: { profile: "Bot", name: "Sorc" },
    });
    useEventStore.setState({
      captures: new Map([[captureMapKey(summary.key!), summary]]),
    });
    getCharacter.mockRejectedValueOnce(new Error("connection lost"));
    // Answers the retry with a promise that never settles: it is the asking that is under test.
    getCharacter.mockReturnValueOnce(new Promise(() => {}));

    const client = new QueryClient({
      defaultOptions: { queries: { retry: false } },
    });
    render(
      <QueryClientProvider client={client}>
        <CharacterViewer />
      </QueryClientProvider>,
    );

    expect(await screen.findByText("Could not load Sorc")).toBeTruthy();
    expect(screen.getByText("connection lost")).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(getCharacter).toHaveBeenCalledTimes(2);
    expect(await screen.findByText("Loading Sorc")).toBeTruthy();
  });
});
