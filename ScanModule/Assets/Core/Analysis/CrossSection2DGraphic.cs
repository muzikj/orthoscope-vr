using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Hardware-accelerated vector UI graphic that renders the 2D millimeter grid, sliced Upper & Lower
	/// cast outlines, and the active Overjet/Overbite right-triangle legs & landmark handles directly
	/// inside a World-Space VR Canvas without Texture2D.SetPixels allocations.
	/// </summary>
	[RequireComponent(typeof(CanvasRenderer))]
	public class CrossSection2DGraphic : MaskableGraphic,
		IPointerDownHandler, IDragHandler, IPointerUpHandler, IPointerMoveHandler, IPointerExitHandler
	{
		public event Action<PointerEventData> PointerDown;
		public event Action<PointerEventData> PointerDrag;
		public event Action<PointerEventData> PointerUp;
		public event Action<PointerEventData> PointerMove;
		public event Action<PointerEventData> PointerExit;

		public void OnPointerDown(PointerEventData eventData) => PointerDown?.Invoke(eventData);
		public void OnDrag(PointerEventData eventData) => PointerDrag?.Invoke(eventData);
		public void OnPointerUp(PointerEventData eventData) => PointerUp?.Invoke(eventData);
		public void OnPointerMove(PointerEventData eventData) => PointerMove?.Invoke(eventData);
		public void OnPointerExit(PointerEventData eventData) => PointerExit?.Invoke(eventData);

		private CrossSectionSliceResult _slice;
		private OverjetOverbiteMeasurementPair _pair;
		private bool _isOverbiteMode;
		private float _zoomMultiplier = 1f;
		private Vector2 _viewCenterMm = Vector2.zero;

		private int _hoveredPointIndex = -1; // -1 none, 0 upper, 1 lower
		private bool _hasHoverPreview;
		private Vector2 _hoverPreviewMm;

		public float ViewHalfSpanMm { get; private set; } = 18f;

		public void SetData(
			CrossSectionSliceResult slice,
			OverjetOverbiteMeasurementPair pair,
			bool isOverbiteMode,
			float zoomMultiplier)
		{
			_slice = slice;
			_pair = pair;
			_isOverbiteMode = isOverbiteMode;
			_zoomMultiplier = Mathf.Clamp(zoomMultiplier, 0.35f, 4.0f);

			float baseHalf = Config.Instance != null ? Config.Instance.crossSectionViewHalfSpanMm : 18f;
			ViewHalfSpanMm = baseHalf / _zoomMultiplier;

			// Center cleanly on the incisor origin (slight right shift so posterior palate stays framed like OrthoAnalyzer)
			_viewCenterMm = new Vector2(ViewHalfSpanMm * 0.22f, 0f);
			SetVerticesDirty();
		}

		public void SetHoverState(int hoveredPointIndex, bool hasPreview, Vector2 previewMm)
		{
			if (_hoveredPointIndex == hoveredPointIndex &&
				_hasHoverPreview == hasPreview &&
				(!hasPreview || (previewMm - _hoverPreviewMm).sqrMagnitude < 1e-4f))
			{
				return;
			}

			_hoveredPointIndex = hoveredPointIndex;
			_hasHoverPreview = hasPreview;
			_hoverPreviewMm = previewMm;
			SetVerticesDirty();
		}

		public Vector2 MmToRectLocal(Vector2 mm)
		{
			Rect r = rectTransform.rect;
			float pixelsPerMm = GetPixelsPerMm(r);
			Vector2 delta = mm - _viewCenterMm;
			return new Vector2(r.center.x + (delta.x * pixelsPerMm), r.center.y + (delta.y * pixelsPerMm));
		}

		public Vector2 RectLocalToMm(Vector2 rectLocal)
		{
			Rect r = rectTransform.rect;
			float pixelsPerMm = GetPixelsPerMm(r);
			if (pixelsPerMm <= 1e-6f) return _viewCenterMm;
			Vector2 deltaPx = rectLocal - r.center;
			return _viewCenterMm + (deltaPx / pixelsPerMm);
		}

		public float GetPixelsPerMm(Rect r)
		{
			float minDim = Mathf.Min(r.width, r.height);
			return minDim / Mathf.Max(ViewHalfSpanMm * 2f, 1f);
		}

		protected override void OnPopulateMesh(VertexHelper vh)
		{
			vh.Clear();

			Rect r = rectTransform.rect;
			if (r.width <= 1f || r.height <= 1f) return;

			// 1. Background fill
			Color bgCol = Config.Instance != null ? Config.Instance.crossSection2DBackgroundColor : new Color(0.97f, 0.98f, 0.99f, 0.96f);
			AddFilledRect(vh, r, bgCol);

			// 2. Millimeter grid (minor 2 mm / major 10 mm + origin crosshairs)
			DrawGrid(vh, r);

			// 3. Sliced Upper & Lower cast contours
			if (_slice != null && _slice.frame.isValid)
			{
				Color upperCol = Config.Instance != null ? Config.Instance.crossSection2DUpperContourColor : new Color(0.12f, 0.16f, 0.24f, 1.00f);
				Color lowerCol = Config.Instance != null ? Config.Instance.crossSection2DLowerContourColor : new Color(0.32f, 0.39f, 0.50f, 1.00f);
				float contourThick = Mathf.Clamp(r.height * 0.0042f, 1.2f, 3.2f);

				DrawSegmentsClipped(vh, r, _slice.upperSegments2D, contourThick, upperCol);
				DrawSegmentsClipped(vh, r, _slice.lowerSegments2D, contourThick, lowerCol);
			}

			// 4. Hover snap preview dot on outline
			if (_hasHoverPreview)
			{
				Vector2 hp = MmToRectLocal(_hoverPreviewMm);
				if (r.Contains(hp))
				{
					float previewR = Mathf.Clamp(r.height * 0.011f, 3.5f, 8f);
					AddCircle(vh, hp, previewR, new Color(0.00f, 0.72f, 0.58f, 0.55f), 14);
				}
			}

			// 5. Active Overjet / Overbite right-triangle legs + landmark points
			if (_slice != null && _slice.frame.isValid && _pair != null)
			{
				bool hasU = _pair.hasUpperPoint;
				bool hasL = _pair.hasLowerPoint;

				Vector2 uPx = hasU ? MmToRectLocal(_slice.frame.UpperLocalTo2DMm(_pair.upperPointLocal)) : Vector2.zero;
				Vector2 lPx = hasL ? MmToRectLocal(_slice.frame.UpperLocalTo2DMm(_pair.lowerPointLocal)) : Vector2.zero;

				if (hasU && hasL)
				{
					Vector2 cornerPx = new(lPx.x, uPx.y);

					Color critCol = Config.Instance != null ? Config.Instance.crossSectionCriticalLegColor  : new Color(0.00f, 0.72f, 0.58f, 1.00f);
					Color secCol  = Config.Instance != null ? Config.Instance.crossSectionSecondaryLegColor : new Color(0.39f, 0.45f, 0.55f, 1.00f);
					Color hypoCol = Config.Instance != null ? Config.Instance.crossSectionHypotenuseColor   : new Color(0.58f, 0.64f, 0.72f, 0.75f);

					float critThick = Mathf.Clamp(r.height * 0.0105f, 2.8f, 7.0f);
					float secThick  = Mathf.Clamp(r.height * 0.0052f, 1.4f, 3.6f);
					float hypoThick = Mathf.Clamp(r.height * 0.0036f, 1.0f, 2.4f);

					// Subtle dashed-style hypotenuse behind legs (if enabled)
					bool showHypo = Config.Instance == null || Config.Instance.showOverjetOverbiteHypotenuse;
					if (showHypo)
					{
						AddSegment(vh, uPx, lPx, hypoThick, hypoCol);
					}

					// Secondary leg first, then critical leg on top so it visually dominates
					if (_isOverbiteMode)
					{
						AddSegment(vh, uPx, cornerPx, secThick, secCol);   // Horizontal (secondary)
						AddSegment(vh, cornerPx, lPx, critThick, critCol); // Vertical (CRITICAL)
					}
					else
					{
						AddSegment(vh, cornerPx, lPx, secThick, secCol);   // Vertical (secondary)
						AddSegment(vh, uPx, cornerPx, critThick, critCol); // Horizontal (CRITICAL)
					}
				}

				float ptRadius = Mathf.Clamp(r.height * 0.015f, 4.5f, 10.5f);
				Color upperPtCol = Config.Instance != null ? Config.Instance.crossSectionUpperPointColor : new Color(0.10f, 0.45f, 0.91f, 1.00f);
				Color lowerPtCol = Config.Instance != null ? Config.Instance.crossSectionLowerPointColor : new Color(0.90f, 0.54f, 0.00f, 1.00f);
				Color hoverRing  = new(0.22f, 0.74f, 0.97f, 0.95f);

				if (hasU)
				{
					if (_hoveredPointIndex == 0) AddCircle(vh, uPx, ptRadius * 1.55f, hoverRing, 18);
					AddCircle(vh, uPx, ptRadius, upperPtCol, 16);
				}
				if (hasL)
				{
					if (_hoveredPointIndex == 1) AddCircle(vh, lPx, ptRadius * 1.55f, hoverRing, 18);
					AddCircle(vh, lPx, ptRadius, lowerPtCol, 16);
				}
			}

			// 6. Clean border frame
			Color borderCol = new(0.75f, 0.80f, 0.86f, 1f);
			float bw = Mathf.Clamp(r.height * 0.004f, 1f, 3f);
			AddSegment(vh, new Vector2(r.xMin, r.yMin), new Vector2(r.xMax, r.yMin), bw, borderCol);
			AddSegment(vh, new Vector2(r.xMax, r.yMin), new Vector2(r.xMax, r.yMax), bw, borderCol);
			AddSegment(vh, new Vector2(r.xMax, r.yMax), new Vector2(r.xMin, r.yMax), bw, borderCol);
			AddSegment(vh, new Vector2(r.xMin, r.yMax), new Vector2(r.xMin, r.yMin), bw, borderCol);
		}

		private void DrawGrid(VertexHelper vh, Rect r)
		{
			Vector2 minMm = RectLocalToMm(new Vector2(r.xMin, r.yMin));
			Vector2 maxMm = RectLocalToMm(new Vector2(r.xMax, r.yMax));

			Color minorCol = new(0.84f, 0.87f, 0.91f, 0.55f);
			Color majorCol = new(0.70f, 0.75f, 0.82f, 0.85f);
			Color axisCol  = new(0.42f, 0.48f, 0.56f, 0.90f);

			float minorW = Mathf.Clamp(r.height * 0.0020f, 0.7f, 1.5f);
			float majorW = Mathf.Clamp(r.height * 0.0032f, 1.0f, 2.2f);
			float axisW  = Mathf.Clamp(r.height * 0.0040f, 1.3f, 2.8f);

			int stepMm = ViewHalfSpanMm > 24f ? 5 : 2;
			int startX = Mathf.CeilToInt(minMm.x / stepMm) * stepMm;
			int endX   = Mathf.FloorToInt(maxMm.x / stepMm) * stepMm;
			for (int x = startX; x <= endX; x += stepMm)
			{
				float px = MmToRectLocal(new Vector2(x, 0f)).x;
				bool isZero  = (x == 0);
				bool isMajor = (x % 10 == 0);
				AddSegment(vh, new Vector2(px, r.yMin), new Vector2(px, r.yMax),
					isZero ? axisW : (isMajor ? majorW : minorW),
					isZero ? axisCol : (isMajor ? majorCol : minorCol));
			}

			int startY = Mathf.CeilToInt(minMm.y / stepMm) * stepMm;
			int endY   = Mathf.FloorToInt(maxMm.y / stepMm) * stepMm;
			for (int y = startY; y <= endY; y += stepMm)
			{
				float py = MmToRectLocal(new Vector2(0f, y)).y;
				bool isZero  = (y == 0);
				bool isMajor = (y % 10 == 0);
				AddSegment(vh, new Vector2(r.xMin, py), new Vector2(r.xMax, py),
					isZero ? axisW : (isMajor ? majorW : minorW),
					isZero ? axisCol : (isMajor ? majorCol : minorCol));
			}
		}

		private void DrawSegmentsClipped(VertexHelper vh, Rect r, List<Vector2> segsMm, float thickness, Color col)
		{
			if (segsMm == null || segsMm.Count < 2) return;

			for (int i = 0; i + 1 < segsMm.Count; i += 2)
			{
				Vector2 a = MmToRectLocal(segsMm[i]);
				Vector2 b = MmToRectLocal(segsMm[i + 1]);

				if (!ClipSegmentToRect(ref a, ref b, r)) continue;
				AddSegment(vh, a, b, thickness, col);
			}
		}

		private static bool ClipSegmentToRect(ref Vector2 p0, ref Vector2 p1, Rect r)
		{
			// Liang-Barsky 2D segment clipping
			float dx = p1.x - p0.x;
			float dy = p1.y - p0.y;
			float t0 = 0f, t1 = 1f;

			if (!ClipTest(-dx, p0.x - r.xMin, ref t0, ref t1)) return false;
			if (!ClipTest( dx, r.xMax - p0.x, ref t0, ref t1)) return false;
			if (!ClipTest(-dy, p0.y - r.yMin, ref t0, ref t1)) return false;
			if (!ClipTest( dy, r.yMax - p0.y, ref t0, ref t1)) return false;

			Vector2 orig0 = p0;
			p0 = new Vector2(orig0.x + t0 * dx, orig0.y + t0 * dy);
			p1 = new Vector2(orig0.x + t1 * dx, orig0.y + t1 * dy);
			return true;
		}

		private static bool ClipTest(float p, float q, ref float t0, ref float t1)
		{
			if (Mathf.Abs(p) < 1e-8f) return q >= 0f;
			float r = q / p;
			if (p < 0f)
			{
				if (r > t1) return false;
				if (r > t0) t0 = r;
			}
			else
			{
				if (r < t0) return false;
				if (r < t1) t1 = r;
			}
			return true;
		}

		private static void AddFilledRect(VertexHelper vh, Rect r, Color col)
		{
			int baseIdx = vh.currentVertCount;
			UIVertex v = UIVertex.simpleVert;
			v.color = col;

			v.position = new Vector3(r.xMin, r.yMin); vh.AddVert(v);
			v.position = new Vector3(r.xMin, r.yMax); vh.AddVert(v);
			v.position = new Vector3(r.xMax, r.yMax); vh.AddVert(v);
			v.position = new Vector3(r.xMax, r.yMin); vh.AddVert(v);

			vh.AddTriangle(baseIdx + 0, baseIdx + 1, baseIdx + 2);
			vh.AddTriangle(baseIdx + 0, baseIdx + 2, baseIdx + 3);
		}

		private static void AddSegment(VertexHelper vh, Vector2 a, Vector2 b, float thickness, Color col)
		{
			Vector2 d = b - a;
			float len = d.magnitude;
			if (len < 0.05f) return;

			Vector2 perp = new Vector2(-d.y, d.x) * (thickness * 0.5f / len);
			int baseIdx = vh.currentVertCount;

			UIVertex v = UIVertex.simpleVert;
			v.color = col;
			v.position = a - perp; vh.AddVert(v);
			v.position = a + perp; vh.AddVert(v);
			v.position = b + perp; vh.AddVert(v);
			v.position = b - perp; vh.AddVert(v);

			vh.AddTriangle(baseIdx + 0, baseIdx + 1, baseIdx + 2);
			vh.AddTriangle(baseIdx + 0, baseIdx + 2, baseIdx + 3);
		}

		private static void AddCircle(VertexHelper vh, Vector2 center, float radius, Color col, int segs)
		{
			int baseIdx = vh.currentVertCount;
			UIVertex v = UIVertex.simpleVert;
			v.color = col;
			v.position = center;
			vh.AddVert(v);

			for (int i = 0; i <= segs; i++)
			{
				float ang = (i / (float)segs) * Mathf.PI * 2f;
				v.position = new Vector3(center.x + Mathf.Cos(ang) * radius, center.y + Mathf.Sin(ang) * radius);
				vh.AddVert(v);
			}

			for (int i = 0; i < segs; i++)
			{
				vh.AddTriangle(baseIdx, baseIdx + 1 + i, baseIdx + 2 + i);
			}
		}
	}
}
