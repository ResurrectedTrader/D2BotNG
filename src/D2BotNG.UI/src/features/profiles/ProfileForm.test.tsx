import { create, type MessageInitShape } from "@bufbuild/protobuf";
import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { ProfileSchema, type Profile } from "@/generated/profiles_pb";
import { ProfileForm } from "./ProfileForm";

// The form reads its option lists from the event store and the entry scripts over
// gRPC (as does the closed path picker); none of that matters here, so all of it
// is stubbed with empty, stable data.
vi.mock("@/stores/event-store", () => {
  const none: never[] = [];
  return {
    useKeyLists: () => none,
    useProxies: () => none,
    useFrameworks: () => none,
    useSchedules: () => none,
    useProfiles: () => none,
  };
});
vi.mock("@/hooks", () => {
  const none: never[] = [];
  return {
    useEntryScripts: () => none,
    useDirectoryListing: () => ({
      data: undefined,
      isLoading: false,
      error: null,
    }),
  };
});

function profile(fields: MessageInitShape<typeof ProfileSchema>): Profile {
  return create(ProfileSchema, {
    name: "Bot1",
    group: "Farming",
    account: "acc",
    character: "Sorc",
    infoTag: "",
    ...fields,
  });
}

function renderForm(p: Profile) {
  const view = render(
    <ProfileForm profile={p} onSubmit={() => {}} onCancel={() => {}} />,
  );
  return {
    rerender: (next: Profile) =>
      view.rerender(
        <ProfileForm profile={next} onSubmit={() => {}} onCancel={() => {}} />,
      ),
  };
}

function field(label: string): HTMLInputElement {
  return screen.getByLabelText(label) as HTMLInputElement;
}

describe("ProfileForm", () => {
  it("keeps what the user typed when only the run counters change", () => {
    const form = renderForm(profile({ runs: 1 }));

    fireEvent.change(field("Info Tag"), { target: { value: "typing" } });
    fireEvent.change(field("Group"), { target: { value: "Keys" } });

    form.rerender(profile({ runs: 2, chickens: 1, deaths: 1 }));

    expect(field("Info Tag").value).toBe("typing");
    expect(field("Group").value).toBe("Keys");
  });

  it("takes changes made elsewhere into fields the user hasn't edited", () => {
    const form = renderForm(profile({}));

    form.rerender(profile({ account: "other", character: "Pala" }));

    expect(field("Account").value).toBe("other");
    expect(field("Character").value).toBe("Pala");
  });

  it("keeps an edited field when the same field changes elsewhere", () => {
    const form = renderForm(profile({}));

    fireEvent.change(field("Character"), { target: { value: "Mine" } });
    form.rerender(profile({ character: "Theirs", account: "other" }));

    expect(field("Character").value).toBe("Mine");
    expect(field("Account").value).toBe("other");
  });
});
