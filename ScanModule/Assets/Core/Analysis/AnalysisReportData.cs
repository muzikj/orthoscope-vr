using System;
using System.Collections.Generic;
using UnityEngine;

namespace ScanModule.Analysis
{
	[Serializable]
	public class ToothWidthRecord
	{
		public int fdiNumber;
		public bool isUpper;
		public bool isMissing;
		public bool hasWidthPair;
		public float widthMm;
	}

	[Serializable]
	public class BoltonRatioBlock
	{
		public string label;
		public bool isValid;
		public int requiredToothCountPerArch;
		public float upperSumMm;
		public float lowerSumMm;
		public float ratioPercent;
		public float normalMeanPercent;
		public float normalStdDevPercent;
		public float deviationPercent;
		public float standardDeviationsFromMean;
		public float maxillarySurplusMm;
		public float mandibularSurplusMm;
		public List<int> missingUpperFdis = new();
		public List<int> missingLowerFdis = new();
		public string interpretation;
	}

	[Serializable]
	public class BoltonAnalysisResult
	{
		public BoltonRatioBlock overall12 = new();
		public BoltonRatioBlock anterior6 = new();
		public List<ToothWidthRecord> toothWidths = new();
	}

	[Serializable]
	public class DistanceMeasurementRecord
	{
		public string id;
		public string displayName;
		public AnalysisToolMode mode;
		public ProjectionPlaneMode projectionPlane;
		public AnatomicalPlane targetPlane;
		public bool isComplete;
		public List<Vector3> pointsUpperLocal = new();
		public List<float> segmentLengthsMm = new();
		public float totalLengthMm;
		public float signedDistanceMm; // populated for DistancePointToPlane
	}

	[Serializable]
	public class AngleMeasurementRecord
	{
		public string id;
		public string displayName;
		public AnalysisToolMode mode;
		public ProjectionPlaneMode projectionPlane;
		public AnatomicalPlane targetPlane;
		public bool isComplete;
		public bool useObtuseAngle;
		public List<Vector3> pointsUpperLocal = new();
		public float acuteAngleDegrees;
		public float obtuseAngleDegrees;
		public float activeAngleDegrees;
	}

	[Serializable]
	public class OverjetOverbiteMeasurementPair
	{
		public bool hasUpperPoint;
		public bool hasLowerPoint;
		public Vector3 upperPointLocal;
		public Vector3 lowerPointLocal;
		public float signedHorizontalMm; // Anterior-posterior leg (positive = upper anterior to lower)
		public float signedVerticalMm;   // Occlusal-vertical leg (positive = upper overlaps below lower)
		public float hypotenuseMm;
		public string interpretation;
	}

	[Serializable]
	public class OverjetOverbiteEntry
	{
		public int incisorFdi; // 11, 12, 21, or 22
		public float planeSlideOffsetMm;
		public float planeYawOffsetDegrees;
		public bool isRotatedPerpendicularToMesialDistal;
		public OverjetOverbiteMeasurementPair overjet = new();
		public OverjetOverbiteMeasurementPair overbite = new();
	}

	[Serializable]
	public class WalaAnalysisEntry
	{
		public WalaAnalysisOption option;
		public bool projectOntoOcclusalPlane = true;
		public bool hasUpperRightPoint;
		public bool hasUpperLeftPoint;
		public bool hasLowerRightPoint;
		public bool hasLowerLeftPoint;
		public Vector3 upperRightLocal;
		public Vector3 upperLeftLocal;
		public Vector3 lowerRightLocal;
		public Vector3 lowerLeftLocal;
		public bool isComplete;
		public float upperWidthMm;
		public float lowerWidthMm;
		public float normalizedTargetMm;
		public float deltaMm;
		public float recommendedExpansionMm;
		public string interpretation;
	}

	[Serializable]
	public class OrthodonticAnalysisReport
	{
		public int schemaVersion = 1;
		public string exportedAtUtc;
		public string upperScanName;
		public string lowerScanName;
		public string lengthUnit;
		public string angleUnit;
		public float rawUnitsToMillimeters;
		public BoltonAnalysisResult bolton = new();
		public List<OverjetOverbiteEntry> overjetOverbite = new();
		public List<WalaAnalysisEntry> walaRidge = new();
		public List<DistanceMeasurementRecord> distances = new();
		public List<AngleMeasurementRecord> angles = new();
	}
}
