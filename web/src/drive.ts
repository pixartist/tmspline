import * as THREE from "three";
import { LineMaterial } from "three/examples/jsm/lines/LineMaterial.js";
import { LineSegments2 } from "three/examples/jsm/lines/LineSegments2.js";
import { LineSegmentsGeometry } from "three/examples/jsm/lines/LineSegmentsGeometry.js";
import type { Editor } from "./editor";

/**
 * The drive line: the path of the latest run driven in the game, live while it is being driven. The TMSpline Openplanet
 * plugin sends the car's position, orientation and speed to the app's server (DriveLog), which the editor polls.
 * The line is coloured by speed; every few metres an arrow shows where the car pointed (white, its head spread in the
 * car's floor) and a tick where its roof pointed (blue).
 */

/** Numbers per sample (DriveLog.Stride): time, position, forward, up, speed. */
const STRIDE = 11;
const POLL_MS = 200;
/** Between orientation markers, along the line. */
const MARKER_SPACING = 10;
/** Samples further apart than this are not joined (respawn at a checkpoint). */
const JUMP = 40;
/** Speed colours: blue at standstill, through green and yellow to red at this speed (km/h) and above. */
const FAST = 600;
const ARROW = 5, ARROW_HEAD = 1.6, ARROW_SPREAD = 1.1, UP_TICK = 3;
const STORAGE_KEY = "tmspline.driveLine";

/** The game's height of the editor's height 0 (MapExporter.Heights): Stadium and Blue Bay 8 m, the others 0. */
const groundY = (environment?: string) => (!environment || environment === "BlueBay" ? 8 : 0);

interface DriveResponse {
  run: number;
  map: string;
  mapSize: [number, number, number];
  from: number;
  total: number;
  samples: number[];
}

export class DriveLine {
  enabled = false;
  /** Called when the run or its numbers change (for the button's tooltip and the legend). */
  onChange: () => void = () => {};

  private run = 0;
  private mapSize: [number, number, number] = [48, 40, 48];
  /** The run's samples as received (game coordinates). */
  private samples: number[] = [];
  private timer: number | null = null;
  private polling = false;
  private dirty = false;
  private readonly group = new THREE.Group();
  private readonly lineMaterial = new LineMaterial({ vertexColors: true, linewidth: 3 });
  private readonly markerMaterial = new LineMaterial({ vertexColors: true, linewidth: 1.5 });
  private line: LineSegments2 | null = null;
  private markers: LineSegments2 | null = null;
  private readonly legend = document.createElement("div");
  /** The environment the line was placed for (the track's origin height depends on it). */
  private placedFor: string | undefined = undefined;

  constructor(private readonly editor: Editor) {
    this.group.visible = false;
    editor.overlay.add(this.group);
    this.legend.style.cssText = "position:absolute;left:12px;bottom:12px;z-index:5;padding:6px 10px;border-radius:6px;background:rgba(20,22,26,0.85);color:#e8e8e8;font:12px/1.5 system-ui,sans-serif;pointer-events:none";
    this.legend.hidden = true;
    editor.renderer.domElement.parentElement?.append(this.legend);
    new ResizeObserver(() => this.setResolution()).observe(editor.renderer.domElement);
    // On by default: only an explicit switch-off by the user is remembered.
    if (localStorage.getItem(STORAGE_KEY) !== "0") this.setEnabled(true, false);
  }

  setEnabled(on: boolean, remember = true): void {
    this.enabled = on;
    if (remember) localStorage.setItem(STORAGE_KEY, on ? "1" : "0");
    this.group.visible = on;
    this.legend.hidden = !on;
    if (this.timer !== null) window.clearInterval(this.timer);
    this.timer = on ? window.setInterval(() => void this.poll(), POLL_MS) : null;
    if (on) void this.poll();
    this.updateLegend();
    this.onChange();
  }

  /** Samples in the line. */
  get count(): number {
    return this.samples.length / STRIDE;
  }

  private async poll(): Promise<void> {
    if (this.polling || !this.enabled) return;
    this.polling = true;
    try {
      const response = await fetch(`/api/game/drive?run=${this.run}&from=${this.count}`);
      if (response.status === 200) {
        const data = (await response.json()) as DriveResponse;
        if (data.run !== this.run || data.from === 0) {
          this.run = data.run;
          this.samples = [];
          this.dirty = true;
        }
        if (Array.isArray(data.mapSize) && data.mapSize.length === 3) this.mapSize = data.mapSize;
        if (data.from === this.count && data.samples.length) {
          for (const v of data.samples) this.samples.push(v);
          this.dirty = true;
        }
      }
    } catch {
      // The app's server is not reachable (plain browser, or it is restarting): try again on the next poll.
    } finally {
      this.polling = false;
    }
    if (this.placedFor !== this.editor.map.environment) this.dirty = true;
    if (this.dirty) {
      this.dirty = false;
      this.rebuild();
      this.updateLegend();
      this.onChange();
    }
  }

  /** Builds the line and its markers from all samples, in the editor's coordinates. */
  private rebuild(): void {
    this.placedFor = this.editor.map.environment;
    const ox = this.mapSize[0] * 16, oy = groundY(this.placedFor), oz = this.mapSize[2] * 16;
    const s = this.samples, n = this.count;
    const linePositions: number[] = [], lineColors: number[] = [];
    const markerPositions: number[] = [], markerColors: number[] = [];
    const color = new THREE.Color();
    const p = new THREE.Vector3(), q = new THREE.Vector3(), dir = new THREE.Vector3(), up = new THREE.Vector3(), side = new THREE.Vector3();
    const tip = new THREE.Vector3(), back = new THREE.Vector3();
    const speedColor = (i: number) => color.setHSL(0.66 * (1 - Math.min(1, Math.max(0, s[i * STRIDE + 10]) / FAST)), 1, 0.5);
    const at = (i: number, v: THREE.Vector3) => v.set(s[i * STRIDE + 1] - ox, s[i * STRIDE + 2] - oy, s[i * STRIDE + 3] - oz);
    const push = (list: number[], v: THREE.Vector3) => list.push(v.x, v.y, v.z);
    const pushColor = (list: number[], c: THREE.Color) => list.push(c.r, c.g, c.b, c.r, c.g, c.b);
    let sinceMarker = MARKER_SPACING;
    for (let i = 0; i < n; i++) {
      at(i, p);
      if (i > 0) {
        at(i - 1, q);
        const d = p.distanceTo(q);
        if (d <= JUMP) {
          push(linePositions, q);
          push(linePositions, p);
          pushColor(lineColors, speedColor(i));
          sinceMarker += d;
        } else sinceMarker = MARKER_SPACING;
      }
      if (sinceMarker < MARKER_SPACING) continue;
      sinceMarker = 0;
      const o = i * STRIDE;
      dir.set(s[o + 4], s[o + 5], s[o + 6]).normalize();
      up.set(s[o + 7], s[o + 8], s[o + 9]).normalize();
      side.crossVectors(dir, up).normalize();
      // Forward arrow (white), its head spread sideways in the car's floor.
      tip.copy(p).addScaledVector(dir, ARROW);
      push(markerPositions, p); push(markerPositions, tip);
      for (const sign of [1, -1]) {
        back.copy(tip).addScaledVector(dir, -ARROW_HEAD).addScaledVector(side, sign * ARROW_SPREAD);
        push(markerPositions, tip); push(markerPositions, back);
      }
      color.set(0xffffff);
      for (let k = 0; k < 3; k++) pushColor(markerColors, color);
      // Up tick (blue).
      tip.copy(p).addScaledVector(up, UP_TICK);
      push(markerPositions, p); push(markerPositions, tip);
      pushColor(markerColors, color.set(0x3da5ff));
    }
    this.line = this.replace(this.line, linePositions, lineColors, this.lineMaterial);
    this.markers = this.replace(this.markers, markerPositions, markerColors, this.markerMaterial);
    this.setResolution();
  }

  private replace(old: LineSegments2 | null, positions: number[], colors: number[], material: LineMaterial): LineSegments2 | null {
    if (old) {
      this.group.remove(old);
      old.geometry.dispose();
    }
    if (!positions.length) return null;
    const geometry = new LineSegmentsGeometry();
    geometry.setPositions(positions);
    geometry.setColors(colors);
    const lines = new LineSegments2(geometry, material);
    lines.raycast = () => {};
    lines.frustumCulled = false;
    lines.renderOrder = 30;
    this.group.add(lines);
    return lines;
  }

  private setResolution(): void {
    const el = this.editor.renderer.domElement;
    for (const m of [this.lineMaterial, this.markerMaterial]) m.resolution.set(el.clientWidth, el.clientHeight);
  }

  /** Length, time and top speed of the run. */
  get stats(): { length: number; seconds: number; topSpeed: number } {
    const s = this.samples, n = this.count;
    let length = 0, topSpeed = 0;
    for (let i = 0; i < n; i++) {
      topSpeed = Math.max(topSpeed, s[i * STRIDE + 10]);
      if (i === 0) continue;
      const dx = s[i * STRIDE + 1] - s[(i - 1) * STRIDE + 1], dy = s[i * STRIDE + 2] - s[(i - 1) * STRIDE + 2], dz = s[i * STRIDE + 3] - s[(i - 1) * STRIDE + 3];
      const d = Math.hypot(dx, dy, dz);
      if (d <= JUMP) length += d;
    }
    return { length, seconds: n ? s[(n - 1) * STRIDE] / 1000 : 0, topSpeed };
  }

  private updateLegend(): void {
    if (!this.enabled) return;
    this.legend.replaceChildren();
    const title = document.createElement("div");
    title.style.fontWeight = "600";
    title.textContent = "Drive line";
    const info = document.createElement("div");
    if (!this.count) info.textContent = "Waiting for a run in the game (TMSpline plugin)…";
    else {
      const { length, seconds, topSpeed } = this.stats;
      info.textContent = `Run ${this.run}: ${Math.round(length)} m, ${seconds.toFixed(1)} s, top ${Math.round(topSpeed)} km/h`;
    }
    const scale = document.createElement("div");
    const bar = document.createElement("span");
    bar.style.cssText = `display:inline-block;width:120px;height:6px;margin:0 6px;vertical-align:middle;border-radius:3px;background:linear-gradient(to right, ${[0, 0.25, 0.5, 0.75, 1].map((f) => `hsl(${Math.round(0.66 * (1 - f) * 360)},100%,50%)`).join(",")})`;
    scale.append("0", bar, `${FAST}+ km/h`);
    const key = document.createElement("div");
    key.style.opacity = "0.8";
    key.textContent = `White arrows: heading, blue ticks: car's up, every ${MARKER_SPACING} m`;
    this.legend.append(title, info, scale, key);
  }
}
