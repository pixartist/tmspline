const COLLAPSED_KEY = "tmspline.helpCollapsed";

const CONTROLS: [string, string][] = [
  ["Drag point / handle / block", "Move on the plane that faces you: over the ground seen from above, sideways and in height seen from the side (a faint grid shows it)"],
  ["+ Shift", "Keep height (move on the ground plane, whatever the view)"],
  ["+ Alt (once dragging)", "Change height only"],
  ["+ Ctrl", "Snap to 1 m"],
  ["Drag orange ring", "Bank the road (Ctrl: 5° steps)"],
  ["Q / E", "Bank −5° / +5° (Shift: 15°)"],
  ["[ / ]", "Width −1 / +1 m at the point (Shift: 4 m)"],
  ["Shape (inspector)", "Sausage · flat · half-pipe · pipe, blended between points"],
  ["Click road", "Select segment (surface, borders, effects)"],
  ["Gate", "Start · checkpoint · finish · effects · cars, anywhere on the road"],
  ["T", "New track in the map (click a grey point or road to edit another track)"],
  ["Ctrl+click ground", "Extend the track"],
  ["N / Del", "Add point at the end · delete point"],
  ["I, then click road", "Insert a point there (preview while hovering; Esc cancels)"],
  ["P / H, then click road", "On any track's road (that track becomes the one you edit): place an item (the kind chosen beside the Item button: pillars, turnstiles, barriers, lights, the game's gates ...) / cut a hole there (Gap button: leave out the road); drag the diamond marker to move it. An item stays in hand for the next click (Q / E turn it, Ctrl+wheel in 15° steps; or press and drag: it turns to the cursor and is placed on release, in 15° steps with Snap on; Esc or right click: done); over a placed item it attaches to that one (R: its other end, Shift: on the surface); on a game block it stands on the block"],
  ["B, then click map", "Place a vanilla game block (R rotate, PgUp/PgDn or Ctrl+wheel level, Tab grid / free, Esc or right click: done); drag the selected block (seen from the side: also up and down)"],
  ["Click / Shift+click block", "Select a block / add or remove it (several: drag one to move all, Del deletes, PgUp/PgDn raise)"],
  ["Shift+click point", "Add the point to the selection or remove it (several: drag one to move all, Del deletes)"],
  ["Left drag empty space", "Select the active track's points in the rectangle, or else blocks (Shift: add, Ctrl: remove)"],
  ["X", "Snap mode: points and free blocks snap to the grid (step next to the Snap button; Ctrl while dragging ignores it)"],
  ["M / Shift+M", "Smooth selection / whole track (strength: slider next to Smooth)"],
  ["Alt + left drag", "Orbit (Alt+Shift: pan)"],
  ["Right drag / wheel", "Pan / zoom"],
  ["W S / A D", "Fly along the view / sideways (speed follows the distance to the road)"],
  ["Space", "Camera up"],
  ["F / G", "Frame track · axis gizmo (points, handles, selected blocks)"],
  ...(import.meta.env.DEV ? [["K", "Pin mode: click spots on the road or land to pin them with a note (Copy: for a bug report)"] as [string, string]] : []),
  ["Ctrl+Z / Ctrl+Y", "Undo / redo"],
  ["Ctrl+S / Ctrl+Shift+S", "Save / save a copy under a new name"],
];

/** Collapsible controls overview in the bottom-right corner of the viewport. */
export function createControlsHelp(viewport: HTMLElement): void {
  const box = document.createElement("section");
  box.className = "controls-help";

  const header = document.createElement("button");
  header.className = "controls-help-header";
  header.title = "Show or hide the controls";

  const table = document.createElement("dl");
  for (const [keys, action] of CONTROLS) {
    table.append(Object.assign(document.createElement("dt"), { textContent: keys }));
    table.append(Object.assign(document.createElement("dd"), { textContent: action }));
  }

  const apply = (collapsed: boolean) => {
    box.classList.toggle("collapsed", collapsed);
    header.textContent = collapsed ? "Controls ▴" : "Controls ▾";
    localStorage.setItem(COLLAPSED_KEY, collapsed ? "1" : "0");
  };
  header.addEventListener("click", () => apply(!box.classList.contains("collapsed")));
  apply(localStorage.getItem(COLLAPSED_KEY) === "1");

  box.append(header, table);
  viewport.appendChild(box);
}
