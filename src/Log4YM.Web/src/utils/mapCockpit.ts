import L from 'leaflet';

/**
 * Geometry of the 2D Map panel's "cockpit": a sidebar on the left with a globe
 * bulging out of it over the map. The globe scales with the panel so it never
 * hides most of the map, and is dropped when the panel is too small for it.
 */

/** Width of the cockpit sidebar, px. */
export const COCKPIT_SIDEBAR_WIDTH = 200;
/** Globe size on a large panel, px (the original fixed size). */
export const COCKPIT_MAX_GLOBE = 700;
/** Below this the globe is hidden: it would barely clear the sidebar. */
export const COCKPIT_MIN_GLOBE = 300;
/** The globe never takes more than this share of the panel width or height. */
export const COCKPIT_MAX_WIDTH_SHARE = 0.4;
export const COCKPIT_MAX_HEIGHT_SHARE = 0.9;

export interface CockpitLayout {
  showGlobe: boolean;
  /** Globe diameter, px */
  globeSize: number;
  /** Globe left edge relative to the panel (negative: it starts off-panel) */
  globeLeft: number;
  /** The visible bulge to the right of the sidebar: its left edge and width */
  bulgeLeft: number;
  bulgeWidth: number;
  /** Left edge of the bulge's circle, relative to the bulge box */
  circleLeft: number;
  /** How much of the map, from the left edge, the cockpit covers */
  coveredWidth: number;
}

export function cockpitLayout(panelWidth: number, panelHeight: number): CockpitLayout {
  const size = Math.floor(Math.min(
    COCKPIT_MAX_GLOBE,
    panelWidth * COCKPIT_MAX_WIDTH_SHARE,
    panelHeight * COCKPIT_MAX_HEIGHT_SHARE,
  ));
  const bulgeLeft = COCKPIT_SIDEBAR_WIDTH - 2; // sits on the sidebar's 2px border

  if (!Number.isFinite(size) || size < COCKPIT_MIN_GLOBE) {
    return {
      showGlobe: false, globeSize: 0, globeLeft: 0,
      bulgeLeft, bulgeWidth: 0, circleLeft: 0,
      coveredWidth: COCKPIT_SIDEBAR_WIDTH,
    };
  }

  // The original design: a 700px globe 100px off the left edge. Keep that proportion.
  const globeLeft = -Math.round(size / 7);
  const globeRight = size + globeLeft;
  return {
    showGlobe: true,
    globeSize: size,
    globeLeft,
    bulgeLeft,
    bulgeWidth: globeRight - bulgeLeft,
    circleLeft: globeLeft - bulgeLeft,
    coveredWidth: Math.max(COCKPIT_SIDEBAR_WIDTH, globeRight),
  };
}

/**
 * The map center that puts `target` in the middle of the part of the map not
 * covered on the left by `leftInset` px, at `zoom`.
 */
export function centerInVisibleArea(
  map: Pick<L.Map, 'project' | 'unproject'>,
  target: L.LatLngExpression,
  zoom: number,
  leftInset: number,
): L.LatLng {
  if (!leftInset || leftInset <= 0) return L.latLng(target);
  const point = map.project(target, zoom).subtract([leftInset / 2, 0]);
  return map.unproject(point, zoom);
}
