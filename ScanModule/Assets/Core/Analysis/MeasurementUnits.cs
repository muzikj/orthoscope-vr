using System.Globalization;
using UnityEngine;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Scale-invariant unit conversion utility for orthodontic measurements.
	/// Operates strictly on raw scan-local distances so VR uniform scaling (UIEvents.OnScaleRequested)
	/// never distorts clinical measurements.
	/// </summary>
	public static class MeasurementUnits
	{
		public const float MillimetersPerInch = 25.4f;

		public static bool IsMetric => Config.Instance == null || Config.Instance.isMetric;
		public static bool UseDegrees => Config.Instance == null || Config.Instance.useDegrees;
		public static string LengthUnitSuffix => IsMetric ? "mm" : "in";
		public static string AngleUnitSuffix => UseDegrees ? "deg" : "rad";
		public static string AngleDisplaySymbol => UseDegrees ? "\u00B0" : " rad";

		public static float GetRatioFactor(MeasurementScaleRatio ratio)
		{
			return ratio switch
			{
				MeasurementScaleRatio.Ratio1To1    => 1f,
				MeasurementScaleRatio.Ratio1To10   => 10f,
				MeasurementScaleRatio.Ratio1To100  => 100f,
				MeasurementScaleRatio.Ratio1To1000 => 1000f,
				_                                  => 10f
			};
		}

		/// <summary>
		/// Multiplier converting 1 raw scan-local unit into the currently configured display unit (mm or in).
		/// </summary>
		public static float GetRawLocalToDisplayUnitFactor()
		{
			MeasurementScaleRatio ratio = Config.Instance != null
				? Config.Instance.measurementScaleRatio
				: MeasurementScaleRatio.Ratio1To10;
			bool inverse = Config.Instance == null || Config.Instance.isInverseScaleRatio;

			float factor = GetRatioFactor(ratio);
			return inverse ? (1f / factor) : factor;
		}

		/// <summary>
		/// Multiplier converting 1 raw scan-local unit into clinical millimeters (used for Bolton, WALA & Overjet/Overbite).
		/// </summary>
		public static float GetRawLocalToMillimetersFactor()
		{
			float toConfigured = GetRawLocalToDisplayUnitFactor();
			return IsMetric ? toConfigured : (toConfigured * MillimetersPerInch);
		}

		public static float RawLocalToMillimeters(float rawLocalDistance)
		{
			return rawLocalDistance * GetRawLocalToMillimetersFactor();
		}

		public static float MillimetersToDisplayUnits(float millimeters)
		{
			return IsMetric ? millimeters : (millimeters / MillimetersPerInch);
		}

		public static float RawLocalToDisplayUnits(float rawLocalDistance)
		{
			return rawLocalDistance * GetRawLocalToDisplayUnitFactor();
		}

		public static float MillimetersToRawLocal(float millimeters)
		{
			float factor = GetRawLocalToMillimetersFactor();
			return factor > 1e-8f ? (millimeters / factor) : millimeters;
		}

		public static string FormatLengthFromMm(float millimeters, bool includeSign = false)
		{
			float displayVal = MillimetersToDisplayUnits(millimeters);
			string fmt = IsMetric ? "0.00" : "0.000";
			string prefix = (includeSign && displayVal > 0f) ? "+" : string.Empty;
			return $"{prefix}{displayVal.ToString(fmt, CultureInfo.InvariantCulture)} {LengthUnitSuffix}";
		}

		public static string FormatLengthFromRawLocal(float rawLocalDistance, bool includeSign = false)
		{
			return FormatLengthFromMm(RawLocalToMillimeters(rawLocalDistance), includeSign);
		}

		public static float DegreesToDisplayAngle(float degrees)
		{
			return UseDegrees ? degrees : (degrees * Mathf.Deg2Rad);
		}

		public static string FormatAngleFromDegrees(float degrees)
		{
			if (UseDegrees)
			{
				return $"{degrees.ToString("0.0", CultureInfo.InvariantCulture)}\u00B0";
			}
			float rad = degrees * Mathf.Deg2Rad;
			return $"{rad.ToString("0.000", CultureInfo.InvariantCulture)} rad";
		}
	}
}
