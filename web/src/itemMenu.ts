// The menu of item kinds (the Item button's and the placed item's "Kind"): as a select with headings, but each kind
// with a small drawing of it, which a select cannot show.

import type { ItemCatalog, ItemFamily } from "./placeables";

const GREY = "#c9ced6", METAL = "#9aa3ad", RED = "#e8565a", LIGHT = "#fff2b0", INFLATABLE = "#e8b020";

/**
 * A drawing per kind (by the kind's key in the core's catalogue): our own line drawings in a 24 x 24 box, in the colour
 * of the kind's stand-in. They are not the game's icons (those are Nadeo's and are not shipped).
 */
const ICONS: Record<string, { color: string; draw: string }> = {
  // ---- Obstacles
  Pillar: { color: GREY, draw: '<ellipse cx="12" cy="5" rx="5" ry="2"/><path d="M7 5v14c0 1.1 2.2 2 5 2s5-.9 5-2V5"/>' },
  PillarRect: { color: GREY, draw: '<path d="M12 2.5l5 2.5-5 2.5L7 5z"/><path d="M7 5v13.5l5 2.5 5-2.5V5M12 7.5V21"/>' },
  Pusher: { color: GREY, draw: '<rect x="3" y="7" width="9" height="10" rx="1"/><path d="M14.5 12H21M18 9l3 3-3 3M3 20h18"/>' },
  Turnstile: { color: GREY, draw: '<circle cx="12" cy="12" r="1.8"/><path d="M12 10.2V4.5M13.6 12.9l4.9 2.9M10.4 12.9l-4.9 2.9"/><path d="M17 3.3a10 10 0 0 1 4.8 7M19.7 8.2l2.1 2.1 1.3-2.7"/>' },
  Rotor: { color: GREY, draw: '<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="1"/><circle cx="12" cy="6.8" r="1.9"/><circle cx="17.2" cy="12" r="1.9"/><circle cx="12" cy="17.2" r="1.9"/><circle cx="6.8" cy="12" r="1.9"/>' },
  RotorFrame: { color: METAL, draw: '<path d="M5.5 21V4h13v17M3.5 21h4M16.5 21h4M5.5 8l3-4M18.5 8l-3-4"/><circle cx="12" cy="13" r="1.6"/>' },
  Tube: { color: GREY, draw: '<ellipse cx="6" cy="12" rx="2.5" ry="5"/><path d="M6 7h12c1.4 0 2.5 2.2 2.5 5s-1.1 5-2.5 5H6"/>' },
  Ramp: { color: GREY, draw: '<path d="M3 19L21 8v11z"/><path d="M9 19v-3.7M15 19v-7.3"/>' },
  // ---- Barriers
  TrackBarrier: { color: "#d8d8d8", draw: '<rect x="2.5" y="8" width="19" height="7" rx="1"/><path d="M6 15v4M18 15v4M8.5 8l-3 7M14 8l-3 7M19.5 8l-3 7"/>' },
  Barrier: { color: "#d8d8d8", draw: '<path d="M5.5 5v15M18.5 5v15M2.5 9h19M2.5 14.5h19"/>' },
  // ---- Signs and decoration
  CurveSign: { color: RED, draw: '<rect x="3.5" y="3" width="17" height="11" rx="1"/><path d="M12 14v7.5M7.5 5.5l3.5 3-3.5 3M13 5.5l3.5 3-3.5 3"/>' },
  WrongWaySign: { color: RED, draw: '<circle cx="12" cy="9" r="6.5"/><path d="M8 9h8M12 15.5v6"/>' },
  Flag: { color: "#f2f2f2", draw: '<path d="M6 2.5v19M6 4h12l-3.5 3.5L18 11H6"/>' },
  ShowRig: { color: METAL, draw: '<path d="M2 8h20M2 16h20M2 8l4 8 4-8 4 8 4-8 4 8"/>' },
  TunnelArch: { color: METAL, draw: '<path d="M3.5 21v-8.5a8.5 8.5 0 0 1 17 0V21M7.5 21v-8.5a4.5 4.5 0 0 1 9 0V21M3.5 21h4M16.5 21h4"/>' },
  // ---- Lights
  LightTube: { color: LIGHT, draw: '<rect x="10.3" y="2.5" width="3.4" height="19" rx="1.7"/><path d="M4.5 7.5h3M4.5 12h3M4.5 16.5h3M16.5 7.5h3M16.5 12h3M16.5 16.5h3"/>' },
  LightCube: { color: LIGHT, draw: '<path d="M12 3l8 4.5v9L12 21l-8-4.5v-9z"/><path d="M4 7.5l8 4.5 8-4.5M12 12v9"/>' },
  LightCylinder: { color: LIGHT, draw: '<ellipse cx="12" cy="7.5" rx="7.5" ry="3"/><path d="M4.5 7.5v9c0 1.7 3.4 3 7.5 3s7.5-1.3 7.5-3v-9"/>' },
  LightSphere: { color: LIGHT, draw: '<circle cx="12" cy="12" r="8.5"/><path d="M3.5 12c0 1.7 3.8 3 8.5 3s8.5-1.3 8.5-3"/>' },
  LightCone: { color: LIGHT, draw: '<path d="M12 2.5L6 18.5c0 1.4 2.7 2.5 6 2.5s6-1.1 6-2.5z"/><path d="M6 18.5c0-1.4 2.7-2.5 6-2.5s6 1.1 6 2.5"/>' },
  // ---- Inflatables
  InflatableBorder: { color: INFLATABLE, draw: '<rect x="2" y="10.5" width="20" height="5.5" rx="2.75"/><path d="M8.5 10.5c.9 1.5.9 4 0 5.5M15.5 10.5c.9 1.5.9 4 0 5.5M2 20h20"/>' },
  InflatableMat: { color: INFLATABLE, draw: '<path d="M12 5.5l9 4.5-9 4.5L3 10z"/><path d="M3 10v3.5l9 4.5 9-4.5V10M12 14.5V18"/>' },
  InflatableMatSlope: { color: INFLATABLE, draw: '<path d="M3 19h18V8c-7 0-12.5 4.5-18 11z"/>' },
  InflatableMatToTube: { color: INFLATABLE, draw: '<path d="M7.5 8H5a1.5 1.5 0 0 0-1.5 1.5v5A1.5 1.5 0 0 0 5 16h2.5M16.5 8H19a1.5 1.5 0 0 1 1.5 1.5v5A1.5 1.5 0 0 1 19 16h-2.5"/><circle cx="12" cy="12" r="6"/>' },
  InflatableTube: { color: INFLATABLE, draw: '<ellipse cx="5.5" cy="12" rx="2.5" ry="5"/><path d="M5.5 7h13c1.4 0 2.5 2.2 2.5 5s-1.1 5-2.5 5h-13M11.5 7c1.3 1.5 1.3 8.5 0 10M16 7c1.3 1.5 1.3 8.5 0 10"/>' },
  // ---- Gates (the game's): a gate with what it is for inside
  EffectGate: { color: "#f0c020", draw: '<path d="M4 21V5.5h16V21"/><path d="M13.2 8.5l-3.7 5.2h4.2l-2.2 4.8"/>' },
  CarGate: { color: "#f2f2f2", draw: '<path d="M4 21V5.5h16V21"/><path d="M7.5 17.5v-3l1.6-3.2h5.8l1.6 3.2v3zM7.5 14.5h9"/>' },
  StartGate: { color: "#20d040", draw: '<path d="M4 21V5.5h16V21"/><path d="M10 9.5l6 3.7-6 3.7z"/>' },
  CheckpointGate: { color: "#4c9cff", draw: '<path d="M4 21V5.5h16V21"/><path d="M8 13.5l3 3 5-6.5"/>' },
  FinishGate: { color: RED, draw: '<path d="M4 21V5.5h16V21"/><path d="M8.5 9.5h7v7h-7zM12 9.5v7M8.5 13h7"/>' },
  MultilapGate: { color: "#f0c020", draw: '<path d="M4 21V5.5h16V21"/><path d="M15.6 11.2a4 4 0 1 0 .4 3.3M16.2 8.6v2.8h-2.8"/>' },
};
/** A kind without a drawing of its own (one added to the catalogue later): a plain box. */
const PLAIN = { color: GREY, draw: '<path d="M12 3l8 4.5v9L12 21l-8-4.5v-9z"/><path d="M4 7.5l8 4.5 8-4.5M12 12v9"/>' };

/** The drawing of a kind of item (by the kind's key), as an element to put beside its name. */
export function itemIcon(key: string | undefined): HTMLSpanElement {
  const icon = (key !== undefined && ICONS[key]) || PLAIN;
  const el = Object.assign(document.createElement("span"), { className: "item-icon" });
  el.style.color = icon.color;
  // (Only the constants above go in here, never text from a file.)
  el.innerHTML = `<svg viewBox="0 0 24 24" width="20" height="20" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${icon.draw}</svg>`;
  return el;
}

export interface ItemMenu {
  /** The button that shows the chosen kind and opens the menu. */
  readonly element: HTMLButtonElement;
  /** Shows that kind as the chosen one (the label given where the catalogue has no such kind, or is not there yet). */
  show(key: string, otherLabel?: string): void;
  /** The kinds to offer (the catalogue once it is there). */
  setCatalog(catalog: ItemCatalog): void;
}

/** The menu that is open (only one at a time), to close it from anywhere. */
let closeOpen: (() => void) | null = null;

/**
 * A button showing the chosen kind of item that opens the kinds under their headings, each with its drawing. Choosing
 * one calls onChoose (also the one already chosen: on the toolbar that starts placing it again).
 */
export function createItemMenu(title: string, onChoose: (family: ItemFamily) => void): ItemMenu {
  const element = Object.assign(document.createElement("button"), { type: "button", className: "item-menu", title });
  element.setAttribute("aria-haspopup", "listbox");
  element.setAttribute("aria-expanded", "false");
  let catalog: ItemCatalog | null = null;
  let shown: string | null = null, shownLabel: string | undefined;
  let panel: HTMLDivElement | null = null;

  const show = (key: string, otherLabel?: string) => {
    if (key === shown && otherLabel === shownLabel) return;
    shown = key;
    shownLabel = otherLabel;
    const family = catalog?.families.find((f) => f.key === key);
    const label = Object.assign(document.createElement("span"), { className: "item-menu-label", textContent: family?.label ?? otherLabel ?? "Item" });
    const caret = Object.assign(document.createElement("span"), { className: "item-menu-caret", textContent: "\u25BE" });
    element.replaceChildren(itemIcon(key), label, caret);
  };

  const close = (focus = false) => {
    if (!panel) return;
    panel.remove();
    panel = null;
    closeOpen = null;
    element.setAttribute("aria-expanded", "false");
    window.removeEventListener("pointerdown", outside, true);
    window.removeEventListener("resize", away);
    window.removeEventListener("blur", away);
    window.removeEventListener("scroll", scrolled, true);
    if (focus) element.focus();
    // Else the keys go back to the editor (P, H ...), not to a button that is gone.
    else if (document.activeElement === element) element.blur();
  };
  const away = () => close();
  const outside = (e: Event) => { if (!(e.target instanceof Node && (panel?.contains(e.target) || element.contains(e.target)))) close(); };
  // The page behind scrolled (e.g. the inspector with the button in it): the menu would hang in the air.
  const scrolled = (e: Event) => { if (!(e.target instanceof Node && panel?.contains(e.target))) close(); };

  const open = () => {
    if (panel || !catalog) return;
    closeOpen?.();
    const p = (panel = Object.assign(document.createElement("div"), { className: "item-menu-panel" }));
    p.setAttribute("role", "listbox");
    let group = "";
    for (const family of catalog.families) {
      if (family.group !== group) {
        group = family.group;
        p.append(Object.assign(document.createElement("div"), { className: "item-menu-group", textContent: group }));
      }
      const option = Object.assign(document.createElement("button"), { type: "button", className: "item-menu-option" });
      option.setAttribute("role", "option");
      option.setAttribute("aria-selected", String(family.key === shown));
      option.append(itemIcon(family.key), Object.assign(document.createElement("span"), { textContent: family.label }));
      option.addEventListener("click", () => {
        close();
        show(family.key);
        onChoose(family);
      });
      p.append(option);
    }
    const options = () => Array.from(p.querySelectorAll<HTMLButtonElement>(".item-menu-option"));
    p.addEventListener("keydown", (e) => {
      // The editor's keys (P, H, N ...) are not meant while the menu is open.
      e.stopPropagation();
      const all = options(), at = all.indexOf(document.activeElement as HTMLButtonElement);
      const go = (i: number) => { e.preventDefault(); all[Math.max(0, Math.min(all.length - 1, i))]?.focus(); };
      if (e.key === "Escape") { e.preventDefault(); close(true); }
      else if (e.key === "Tab") close(true);
      else if (e.key === "ArrowDown") go(at + 1);
      else if (e.key === "ArrowUp") go(at - 1);
      else if (e.key === "Home" || e.key === "PageUp") go(0);
      else if (e.key === "End" || e.key === "PageDown") go(all.length - 1);
      else if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey && e.key !== " ") {
        // A letter: the next kind starting with it (as a select does).
        const letter = e.key.toLowerCase();
        const next = [...all.slice(at + 1), ...all.slice(0, at + 1)].find((o) => o.textContent!.toLowerCase().startsWith(letter));
        if (next) go(all.indexOf(next));
      }
    });
    document.body.append(p);
    // Under the button, or above it where there is more room; never off the window.
    const box = element.getBoundingClientRect(), margin = 6;
    const below = window.innerHeight - box.bottom - margin, above = box.top - margin;
    const up = p.offsetHeight > below && above > below;
    p.style.maxHeight = `${Math.max(120, up ? above : below)}px`;
    p.style.minWidth = `${box.width}px`;
    p.style.left = `${Math.max(margin, Math.min(box.left, window.innerWidth - p.offsetWidth - margin))}px`;
    p.style.top = up ? `${Math.max(margin, box.top - p.offsetHeight - 2)}px` : `${box.bottom + 2}px`;
    element.setAttribute("aria-expanded", "true");
    closeOpen = close;
    window.addEventListener("pointerdown", outside, true);
    window.addEventListener("resize", away);
    window.addEventListener("blur", away);
    window.addEventListener("scroll", scrolled, true);
    const current = options().find((o) => o.getAttribute("aria-selected") === "true") ?? options()[0];
    current?.focus({ preventScroll: true });
    current?.scrollIntoView({ block: "nearest" });
  };

  element.addEventListener("click", () => {
    if (panel) close(true);
    else open();
  });
  element.addEventListener("keydown", (e) => {
    if (e.key === "ArrowDown" || e.key === "ArrowUp") {
      e.preventDefault();
      e.stopPropagation();
      open();
    }
  });
  show("");
  return {
    element,
    show,
    setCatalog(c) {
      catalog = c;
      // The label of the kind shown may be known only now.
      const key = shown ?? "";
      shown = null;
      show(key, shownLabel);
    },
  };
}
