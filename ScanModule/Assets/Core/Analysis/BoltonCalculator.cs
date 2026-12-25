using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ScanModule.Analysis
{
	/// <summary>
	/// Computes 12-tooth Overall and 6-tooth Anterior Bolton tooth-size ratios and maxillary/mandibular
	/// surpluses directly from Stage 1 Mesial-Distal width pairs, using clinical means & SDs from Config.
	/// </summary>
	public static class BoltonCalculator
	{
		public static readonly int[] OverallUpperFdi  = { 16, 15, 14, 13, 12, 11, 21, 22, 23, 24, 25, 26 };
		public static readonly int[] OverallLowerFdi  = { 46, 45, 44, 43, 42, 41, 31, 32, 33, 34, 35, 36 };
		public static readonly int[] AnteriorUpperFdi = { 13, 12, 11, 21, 22, 23 };
		public static readonly int[] AnteriorLowerFdi = { 43, 42, 41, 31, 32, 33 };

		public static BoltonAnalysisResult Compute(ScanController upperScan, ScanController lowerScan)
		{
			var result = new BoltonAnalysisResult();

			CollectArchWidths(upperScan, DentalAnatomyDatabase.UpperArchOrder, isUpper: true, result.toothWidths);
			CollectArchWidths(lowerScan, DentalAnatomyDatabase.LowerArchOrder, isUpper: false, result.toothWidths);

			float overallMean = Config.Instance != null ? Config.Instance.boltonOverallMeanPercent : 91.3f;
			float overallSd   = Config.Instance != null ? Config.Instance.boltonOverallStdDevPercent : 1.91f;
			float antMean     = Config.Instance != null ? Config.Instance.boltonAnteriorMeanPercent : 77.2f;
			float antSd       = Config.Instance != null ? Config.Instance.boltonAnteriorStdDevPercent : 1.65f;

			result.overall12 = ComputeBlock(
				"Overall Bolton (12-to-12, 6-6)",
				upperScan, OverallUpperFdi,
				lowerScan, OverallLowerFdi,
				overallMean, overallSd);

			result.anterior6 = ComputeBlock(
				"Anterior Bolton (6-to-6, 3-3)",
				upperScan, AnteriorUpperFdi,
				lowerScan, AnteriorLowerFdi,
				antMean, antSd);

			return result;
		}

		private static void CollectArchWidths(
			ScanController scan,
			int[] archOrder,
			bool isUpper,
			List<ToothWidthRecord> destination)
		{
			if (scan == null || scan.TeethData == null) return;

			for (int i = 0; i < archOrder.Length; i++)
			{
				int fdi = archOrder[i];
				if (!scan.TeethData.TryGetValue(fdi, out ToothData data) || data == null) continue;

				bool isMissing = data.status == ToothStatus.Missing;
				bool hasPair = !isMissing && data.HasWidthPair;
				float widthMm = hasPair
					? MeasurementUnits.RawLocalToMillimeters(Vector3.Distance(data.mesialPointLocal.Value, data.distalPointLocal.Value))
					: 0f;

				destination.Add(new ToothWidthRecord
				{
					fdiNumber = fdi,
					isUpper = isUpper,
					isMissing = isMissing,
					hasWidthPair = hasPair,
					widthMm = widthMm
				});
			}
		}

		private static BoltonRatioBlock ComputeBlock(
			string label,
			ScanController upperScan,
			int[] upperRequired,
			ScanController lowerScan,
			int[] lowerRequired,
			float normalMeanPercent,
			float normalStdDevPercent)
		{
			var block = new BoltonRatioBlock
			{
				label = label,
				requiredToothCountPerArch = upperRequired.Length,
				normalMeanPercent = normalMeanPercent,
				normalStdDevPercent = normalStdDevPercent
			};

			float upperSumMm = SumRequiredArch(upperScan, upperRequired, block.missingUpperFdis);
			float lowerSumMm = SumRequiredArch(lowerScan, lowerRequired, block.missingLowerFdis);

			block.upperSumMm = upperSumMm;
			block.lowerSumMm = lowerSumMm;

			if (block.missingUpperFdis.Count > 0 || block.missingLowerFdis.Count > 0 || upperSumMm <= 1e-5f || lowerSumMm <= 1e-5f)
			{
				block.isValid = false;
				List<int> allMissing = new(block.missingUpperFdis.Count + block.missingLowerFdis.Count);
				allMissing.AddRange(block.missingUpperFdis);
				allMissing.AddRange(block.missingLowerFdis);

				block.interpretation = allMissing.Count > 0
					? $"Cannot calculate: missing or unmarked tooth/teeth {string.Join(", ", allMissing)}."
					: "Cannot calculate: insufficient tooth width data.";
				return block;
			}

			block.isValid = true;
			block.ratioPercent = (lowerSumMm / upperSumMm) * 100f;
			block.deviationPercent = block.ratioPercent - normalMeanPercent;
			block.standardDeviationsFromMean = normalStdDevPercent > 1e-5f
				? (block.deviationPercent / normalStdDevPercent)
				: 0f;

			float meanRatio = normalMeanPercent / 100f;
			if (block.ratioPercent > normalMeanPercent)
			{
				// Lower arch is relatively wider -> Mandibular tooth-size excess
				block.mandibularSurplusMm = Mathf.Max(0f, lowerSumMm - (upperSumMm * meanRatio));
				block.maxillarySurplusMm = 0f;
			}
			else if (block.ratioPercent < normalMeanPercent)
			{
				// Upper arch is relatively wider -> Maxillary tooth-size excess
				block.maxillarySurplusMm = Mathf.Max(0f, upperSumMm - (lowerSumMm / meanRatio));
				block.mandibularSurplusMm = 0f;
			}

			block.interpretation = BuildInterpretation(block);
			return block;
		}

		private static float SumRequiredArch(ScanController scan, int[] requiredFdis, List<int> missingDestination)
		{
			float sumMm = 0f;
			for (int i = 0; i < requiredFdis.Length; i++)
			{
				int fdi = requiredFdis[i];
				if (scan == null || scan.TeethData == null || !scan.TeethData.TryGetValue(fdi, out ToothData t) || t == null)
				{
					missingDestination.Add(fdi);
					continue;
				}

				if (t.status == ToothStatus.Missing || !t.HasWidthPair)
				{
					missingDestination.Add(fdi);
					continue;
				}

				float rawDist = Vector3.Distance(t.mesialPointLocal.Value, t.distalPointLocal.Value);
				if (rawDist <= 1e-6f)
				{
					missingDestination.Add(fdi);
					continue;
				}

				sumMm += MeasurementUnits.RawLocalToMillimeters(rawDist);
			}

			return sumMm;
		}

		private static string BuildInterpretation(BoltonRatioBlock b)
		{
			float absSd = Mathf.Abs(b.standardDeviationsFromMean);
			string ratioStr = b.ratioPercent.ToString("0.00", CultureInfo.InvariantCulture);

			if (absSd <= 1.0f)
			{
				return $"Normal tooth-size harmony ({ratioStr}% within \u00B11 SD).";
			}

			string severity = absSd <= 2.0f ? "Mild" : "Significant";
			if (b.mandibularSurplusMm > 0.005f)
			{
				return $"{severity} mandibular excess: +{MeasurementUnits.FormatLengthFromMm(b.mandibularSurplusMm)} ({ratioStr}%).";
			}
			if (b.maxillarySurplusMm > 0.005f)
			{
				return $"{severity} maxillary excess: +{MeasurementUnits.FormatLengthFromMm(b.maxillarySurplusMm)} ({ratioStr}%).";
			}

			return $"Normal tooth-size harmony ({ratioStr}%).";
		}
	}
}
