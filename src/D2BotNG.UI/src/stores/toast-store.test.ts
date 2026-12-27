import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { toast, useToastStore } from "./toast-store";

describe("toast store", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    useToastStore.setState({ toasts: [] });
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("shows a toast and dismisses it after five seconds", () => {
    toast.success("Saved", "Profile updated");
    expect(useToastStore.getState().toasts).toMatchObject([
      { type: "success", title: "Saved", message: "Profile updated" },
    ]);

    vi.advanceTimersByTime(4999);
    expect(useToastStore.getState().toasts).toHaveLength(1);

    vi.advanceTimersByTime(1);
    expect(useToastStore.getState().toasts).toEqual([]);
  });

  it("removes only the toast that was dismissed", () => {
    toast.info("First");
    toast.error("Second");

    const [first] = useToastStore.getState().toasts;
    useToastStore.getState().removeToast(first.id);

    expect(useToastStore.getState().toasts.map((t) => t.title)).toEqual([
      "Second",
    ]);
  });
});
