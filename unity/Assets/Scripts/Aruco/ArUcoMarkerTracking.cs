using OpenCVForUnity.Calib3dModule;
using OpenCVForUnity.CoreModule;
using OpenCVForUnity.ImgprocModule;
using OpenCVForUnity.ObjdetectModule;
using OpenCVForUnity.UnityUtils;
using OpenCVForUnity.UnityUtils.Helper;
using System;
using System.Collections.Generic;
using UnityEngine;

// Route deprecated symbols to the new UnityIntegration namespace without
// touching the rest of the file. Using-aliases take precedence over the
// `using OpenCVForUnity.UnityUtils*` namespace imports above.
using ARUtils                   = OpenCVForUnity.UnityIntegration.OpenCVARUtils;
using PoseData                  = OpenCVForUnity.UnityIntegration.OpenCVARUtils.PoseData;
using Utils                     = OpenCVForUnity.UnityIntegration.OpenCVMatUtils;
using Source2MatHelperErrorCode = OpenCVForUnity.UnityIntegration.Helper.Source2Mat.Source2MatHelperErrorCode;

namespace TryAR.MarkerTracking
{
    /// <summary>
    /// ArUco marker detection and tracking component.
    /// Handles detection of ArUco markers in camera frames and provides pose estimation.
    /// </summary>
    public class ArUcoMarkerTracking : MonoBehaviour
    {
        /// <summary>
        /// The ArUco dictionary to use for marker detection.
        /// </summary>
        [SerializeField] private ArUcoDictionary _dictionaryId = ArUcoDictionary.DICT_4X4_50;

        [Space(10)]

        /// <summary>
        /// The length of the markers' side in meters.
        /// </summary>
        [SerializeField] private float _markerLength = 0.1f;

        /// <summary>
        /// Coefficient for low-pass filter (0-1). Higher values mean more smoothing.
        /// </summary>
        [Range(0, 1)]
        [SerializeField] private float _poseFilterCoefficient = 0.5f;

        /// <summary>
        /// Division factor for input image resolution. Higher values improve performance but reduce detection accuracy.
        /// </summary>
        [SerializeField] private int _divideNumber = 2;
        
        /// <summary>
        /// Read-only access to the divide number value
        /// </summary>
        public int DivideNumber => _divideNumber;

        // OpenCV matrices for image processing
        /// <summary>
        /// RGB format mat for marker detection and result display.
        /// </summary>
        private Mat _processingRgbMat;

        /// <summary>
        /// Full-size RGBA mat from camera texture.
        /// </summary>
        private Mat _originalWebcamMat;
        
        /// <summary>
        /// Resized mat for intermediate processing.
        /// </summary>
        private Mat _halfSizeMat;

        /// <summary>
        /// The camera intrinsic parameters matrix.
        /// </summary>
        private Mat _cameraIntrinsicMatrix;

        /// <summary>
        /// The camera distortion coefficients.
        /// </summary>
        private MatOfDouble _cameraDistortionCoeffs;

        // ArUco detection related mats and variables
        private Mat _detectedMarkerIds;
        private List<Mat> _detectedMarkerCorners;
        private List<Mat> _rejectedMarkerCandidates;
        private Dictionary markerDictionary;
        private Mat recoveredMarkerIndices;
        private ArucoDetector arucoDetector;

        private bool _isReady = false;
        
        /// <summary>
        /// Read-only access to determine if tracking is ready
        /// </summary>
        public bool IsReady => _isReady;

        /// <summary>
        /// Dictionary storing previous pose data for each marker ID for smoothing.
        /// The fused board pose is stored under <see cref="BoardPoseFilterKey"/>.
        /// </summary>
        private Dictionary<int, PoseData> _prevPoseDataDictionary = new Dictionary<int, PoseData>();

        /// <summary>
        /// Precomputed metric object points (board frame, z = 0 plane) per corner marker id,
        /// built by <see cref="SetBoardLayout"/>. Null until a board layout is supplied.
        /// </summary>
        private Dictionary<int, Point3[]> _boardObjectPointsById;

        /// <summary>Filter key under which the single fused board pose is smoothed.</summary>
        private const int BoardPoseFilterKey = -1;

        /// <summary>True once a board layout has been supplied via <see cref="SetBoardLayout"/>.</summary>
        public bool HasBoardLayout => _boardObjectPointsById != null && _boardObjectPointsById.Count > 0;

        /// <summary>
        /// Temporary Texture2D for converting camera texture to OpenCV Mat.
        /// </summary>
        private Texture2D m_cameraTexture;

        /// <summary>
        /// Initialize the marker tracking system with camera parameters
        /// </summary>
        /// <param name="imageWidth">Camera image width in pixels</param>
        /// <param name="imageHeight">Camera image height in pixels</param>
        /// <param name="cx">Principal point X coordinate</param>
        /// <param name="cy">Principal point Y coordinate</param>
        /// <param name="fx">Focal length X</param>
        /// <param name="fy">Focal length Y</param>
        public void Initialize(int imageWidth, int imageHeight, float cx, float cy, float fx, float fy)
        {
            InitializeMatrices(imageWidth, imageHeight, cx, cy, fx, fy);        
        }

        /// <summary>
        /// Initialize all OpenCV matrices and detector parameters
        /// </summary>
        private void InitializeMatrices(int originalWidth, int originalHeight, float cX, float cY, float fX, float fY)
        {            
            // Processing dimensions (scaled by divide number)
            int processingWidth = originalWidth / _divideNumber;
            int processingHeight = originalHeight / _divideNumber;
            fX = fX / _divideNumber;
            fY = fY / _divideNumber;
            cX = cX / _divideNumber;
            cY = cY / _divideNumber;

            // Create camera intrinsic matrix
            _cameraIntrinsicMatrix = new Mat(3, 3, CvType.CV_64FC1);
            _cameraIntrinsicMatrix.put(0, 0, fX);
            _cameraIntrinsicMatrix.put(0, 1, 0);
            _cameraIntrinsicMatrix.put(0, 2, cX);
            _cameraIntrinsicMatrix.put(1, 0, 0);
            _cameraIntrinsicMatrix.put(1, 1, fY);
            _cameraIntrinsicMatrix.put(1, 2, cY);
            _cameraIntrinsicMatrix.put(2, 0, 0);
            _cameraIntrinsicMatrix.put(2, 1, 0);
            _cameraIntrinsicMatrix.put(2, 2, 1.0f);

            // No distortion coefficients for Quest cameras
            _cameraDistortionCoeffs = new MatOfDouble(0, 0, 0, 0);

            // Initialize all processing mats
            _originalWebcamMat = new Mat(originalHeight, originalWidth, CvType.CV_8UC4);
            _halfSizeMat = new Mat(processingHeight, processingWidth, CvType.CV_8UC4);
            _processingRgbMat = new Mat(processingHeight, processingWidth, CvType.CV_8UC3);

            // Create ArUco detection mats
            _detectedMarkerIds = new Mat();
            _detectedMarkerCorners = new List<Mat>();
            _rejectedMarkerCandidates = new List<Mat>();
            markerDictionary = Objdetect.getPredefinedDictionary((int)_dictionaryId);
            recoveredMarkerIndices = new Mat();
            
            // Configure detector parameters for optimal performance
            DetectorParameters detectorParams = new DetectorParameters();
            detectorParams.set_minDistanceToBorder(3);
            detectorParams.set_useAruco3Detection(true);
            detectorParams.set_cornerRefinementMethod(Objdetect.CORNER_REFINE_SUBPIX);
            detectorParams.set_minSideLengthCanonicalImg(20);
            detectorParams.set_errorCorrectionRate(0.8);
            RefineParameters refineParameters = new RefineParameters(10f, 3f, true);

            // Create the ArUco detector
            arucoDetector = new ArucoDetector(markerDictionary, detectorParams, refineParameters);

            // Initialize temporary texture for camera texture conversion
            m_cameraTexture = new Texture2D(originalWidth, originalHeight, TextureFormat.RGBA32, false);

            _isReady = true;
        }

        /// <summary>
        /// Release all OpenCV resources
        /// </summary>
        private void ReleaseResources()
        {
            Debug.Log("Releasing ArUco tracking resources");

            if (_processingRgbMat != null)
                _processingRgbMat.Dispose();

            if (_originalWebcamMat != null)
                _originalWebcamMat.Dispose();
                
            if (_halfSizeMat != null)
                _halfSizeMat.Dispose();
  
            if (arucoDetector != null)
                arucoDetector.Dispose();

            if (_detectedMarkerIds != null)
                _detectedMarkerIds.Dispose();
            
            if (_detectedMarkerCorners != null)
            {
                foreach (var corner in _detectedMarkerCorners)
                {
                    corner.Dispose();
                }
                _detectedMarkerCorners.Clear();
            }

            if (_rejectedMarkerCandidates != null)
            {
                foreach (var rejectedCorner in _rejectedMarkerCandidates)
                {
                    rejectedCorner.Dispose();
                }
                _rejectedMarkerCandidates.Clear();
            }

            if (recoveredMarkerIndices != null)
                recoveredMarkerIndices.Dispose();
        }

        /// <summary>
        /// Handle errors that occur during tracking operations
        /// </summary>
        /// <param name="errorCode">Error code</param>
        /// <param name="message">Error message</param>
        public void HandleError(Source2MatHelperErrorCode errorCode, string message)
        {
            Debug.Log("ArUco tracking error: " + errorCode + ":" + message);
        }

        /// <summary>
        /// Detect ArUco markers in the provided webcam texture
        /// </summary>
        /// <param name="webCamTexture">Input webcam texture</param>
        /// <param name="resultTexture">Optional output texture for visualization</param>
        public void DetectMarker(Texture webCamTexture, Texture2D resultTexture = null)
        {
            if (_isReady)
            {
                if (webCamTexture == null)
                {
                    return;
                }
                
                // Convert camera texture to OpenCV Mat
                Utils.TextureToTexture2D(webCamTexture, m_cameraTexture);
                Utils.Texture2DToMat(m_cameraTexture, _originalWebcamMat);
                
                // Resize for processing
                Imgproc.resize(_originalWebcamMat, _halfSizeMat, _halfSizeMat.size());
                
                // Convert to RGB for ArUco processing
                Imgproc.cvtColor(_halfSizeMat, _processingRgbMat, Imgproc.COLOR_RGBA2RGB);

              
                // Reset detection containers
                _detectedMarkerIds.create(0, 1, CvType.CV_32S);
                _detectedMarkerCorners.Clear();
                _rejectedMarkerCandidates.Clear();
                
                // Detect markers
                arucoDetector.detectMarkers(_processingRgbMat, _detectedMarkerCorners, _detectedMarkerIds, _rejectedMarkerCandidates);
                
                // Draw + write back ONLY when a result texture is requested (the recognition overlay
                // is visible). When it is off, both the drawDetectedMarkers annotation and the
                // MatToTexture2D GPU upload are wasted work every frame — skip them.
                if (resultTexture != null)
                {
                    if (_detectedMarkerCorners.Count == _detectedMarkerIds.total() || _detectedMarkerIds.total() == 0)
                    {
                        Objdetect.drawDetectedMarkers(_processingRgbMat, _detectedMarkerCorners, _detectedMarkerIds, new Scalar(0, 255, 0));
                    }
                    Utils.MatToTexture2D(_processingRgbMat, resultTexture);
                }
            }
        }

        /// <summary>
        /// Estimate pose for each detected marker and update corresponding game objects.
        /// After applying the marker pose, the per-marker rotation offset and scale from
        /// <see cref="ArUcoTrackingAppCoordinator.MarkerGameObjectPair"/> are applied on top.
        /// </summary>
        /// <param name="arObjects">Dictionary mapping marker IDs to pairs (GameObject + offsets)</param>
        /// <param name="camTransform">Camera transform for world-space positioning</param>
        public void EstimatePoseCanonicalMarker(Dictionary<int, ArUcoTrackingAppCoordinator.MarkerGameObjectPair> arObjects, Transform camTransform)
        {
            // Skip if not ready or no markers detected
            if (!_isReady || _detectedMarkerCorners == null || _detectedMarkerCorners.Count == 0)
            {
                return;
            }

            // Define 3D coordinates of marker corners (marker center is at origin)
            using (MatOfPoint3f objectPoints = new MatOfPoint3f(
                new Point3(-_markerLength / 2f, _markerLength / 2f, 0),
                new Point3(_markerLength / 2f, _markerLength / 2f, 0),
                new Point3(_markerLength / 2f, -_markerLength / 2f, 0),
                new Point3(-_markerLength / 2f, -_markerLength / 2f, 0)
            ))
            {
                // Process each detected marker
                for (int i = 0; i < _detectedMarkerCorners.Count; i++)
                {
                    // Get marker ID
                    int currentMarkerId = (int)_detectedMarkerIds.get(i, 0)[0];

                    // Check if this marker has a corresponding game object
                    if (!arObjects.TryGetValue(currentMarkerId, out var pair) || pair == null || pair.gameObject == null)
                        continue;

                    using (Mat rotationVec = new Mat(1, 1, CvType.CV_64FC3))
                    using (Mat translationVec = new Mat(1, 1, CvType.CV_64FC3))
                    using (Mat corner_4x1 = _detectedMarkerCorners[i].reshape(2, 4))
                    using (MatOfPoint2f imagePoints = new MatOfPoint2f(corner_4x1))
                    {
                        // Solve PnP to get marker pose
                        Calib3d.solvePnP(objectPoints, imagePoints, _cameraIntrinsicMatrix, _cameraDistortionCoeffs, rotationVec, translationVec);
                        
                        // Convert to Unity coordinate system
                        double[] rvecArr = new double[3];
                        rotationVec.get(0, 0, rvecArr);
                        double[] tvecArr = new double[3];
                        translationVec.get(0, 0, tvecArr);
                        PoseData poseData = ARUtils.ConvertRvecTvecToPoseData(rvecArr, tvecArr);

                        // Get previous pose for this marker (or create new)
                        if (!_prevPoseDataDictionary.TryGetValue(currentMarkerId, out PoseData prevPose))
                        {
                            prevPose = new PoseData();
                            _prevPoseDataDictionary[currentMarkerId] = prevPose;
                        }

                        // Apply low-pass filter if we have previous pose data
                        if (prevPose.Pos != Vector3.zero)
                        {
                            float t = _poseFilterCoefficient;
                            
                            // Filter position with linear interpolation
                            poseData.Pos = Vector3.Lerp(poseData.Pos, prevPose.Pos, t);
                            
                            // Filter rotation with spherical interpolation
                            poseData.Rot = Quaternion.Slerp(poseData.Rot, prevPose.Rot, t);
                        }
                        
                        // Store current pose for next frame
                        _prevPoseDataDictionary[currentMarkerId] = poseData;

                        // Apply the marker pose + per-marker offsets to the GameObject.
                        // Shared with the multi-marker board path (EstimateBoardPose).
                        ApplyPoseToTarget(ref poseData, camTransform, pair);
                    }
                }

                // Optional feature to deactivate objects for markers that weren't detected
                // (Use only if required by your application)
                // foreach (var kvp in arObjects)
                // {
                //     int markerId = kvp.Key;
                //     GameObject obj = kvp.Value;
                //     
                //     // Check if this marker was detected in this frame
                //     bool markerDetectedThisFrame = false;
                //     for (int i = 0; i < _detectedMarkerIds.total(); i++)
                //     {
                //         if ((int)_detectedMarkerIds.get(i, 0)[0] == markerId)
                //         {
                //             markerDetectedThisFrame = true;
                //             break;
                //         }
                //     }
                //     
                //     // Deactivate the object if the marker wasn't detected
                //     if (!markerDetectedThisFrame && obj != null)
                //     {
                //         obj.SetActive(false);
                //     }
                // }
            }
        }

        // ─────────────────────── Multi-marker board pose ───────────────────────

        /// <summary>
        /// Define the physical board from its corner markers for fused, multi-marker pose
        /// estimation. <paramref name="layoutUnits"/> maps each marker id to its four corners
        /// (in the markers' own ArUco detection order) expressed in BOARD UNITS, where
        /// 1 unit = one marker side — i.e. the server's <c>BOARD_LAYOUT</c>.
        /// <paramref name="originUnits"/> is the board-unit point used as the frame origin;
        /// pass the origin marker's centroid so the fused frame coincides with that marker's
        /// own pose.
        ///
        /// Corners are converted to metric object points with the configured
        /// <see cref="_markerLength"/> and the SAME convention as the per-marker path
        /// (+Y up → board y is negated, z = 0). Consequently, when only the origin marker is
        /// visible the fused board pose is identical to <see cref="EstimatePoseCanonicalMarker"/>'s
        /// pose for that marker, so existing per-marker offsets stay valid; additional markers
        /// only stabilize and disambiguate it. The marker's physical size never feeds the
        /// model's size — that is driven solely by the per-pair scale/position offsets.
        /// </summary>
        public void SetBoardLayout(Dictionary<int, Vector2[]> layoutUnits, Vector2 originUnits)
        {
            if (layoutUnits == null)
            {
                _boardObjectPointsById = null;
                return;
            }

            _boardObjectPointsById = new Dictionary<int, Point3[]>();
            foreach (var kvp in layoutUnits)
            {
                Vector2[] corners = kvp.Value;
                if (corners == null || corners.Length == 0)
                    continue;

                Point3[] pts = new Point3[corners.Length];
                for (int k = 0; k < corners.Length; k++)
                {
                    double x = (corners[k].x - originUnits.x) * _markerLength;
                    double y = (corners[k].y - originUnits.y) * _markerLength;
                    pts[k] = new Point3(x, -y, 0); // y negated → +Y up, matching the per-marker frame
                }
                _boardObjectPointsById[kvp.Key] = pts;
            }
        }

        /// <summary>
        /// Estimate ONE fused board pose from every currently-detected corner marker (a single
        /// solvePnP over all matched markers' corners) and apply it — plus each pair's
        /// position/rotation/scale offsets — to the pair GameObjects. The model's size and
        /// placement are driven solely by the per-pair offsets, so they stay fully decoupled
        /// from the physical marker size. Returns the number of markers fused into the pose
        /// (0 = pose not updated this frame).
        /// </summary>
        /// <param name="pairs">Pairs whose GameObjects ride the fused board frame.</param>
        /// <param name="camTransform">Camera transform for world-space positioning.</param>
        /// <param name="minMarkers">Minimum matched corner markers required to update the pose.</param>
        /// <param name="boardWorld">Out: the fused board pose as a WORLD-space matrix (the same pose
        /// written to the pairs). Identity if the pose was not updated.</param>
        /// <param name="reprojError">Out: mean reprojection error (pixels, processing resolution) of
        /// the fused solve. float.MaxValue if the pose was not updated. Lower = a cleaner lock; a high
        /// value flags a misdetected / false marker.</param>
        public int EstimateBoardPose(IEnumerable<ArUcoTrackingAppCoordinator.MarkerGameObjectPair> pairs,
                                     Transform camTransform, int minMarkers,
                                     out Matrix4x4 boardWorld, out float reprojError)
        {
            boardWorld   = Matrix4x4.identity;
            reprojError  = float.MaxValue;

            if (!_isReady || _boardObjectPointsById == null
                || _detectedMarkerCorners == null || _detectedMarkerCorners.Count == 0)
                return 0;

            List<Point3> objPts = new List<Point3>();
            List<Point> imgPts = new List<Point>();
            int used = 0;

            // Gather the corners of every detected marker that belongs to the board layout.
            for (int i = 0; i < _detectedMarkerCorners.Count; i++)
            {
                int id = (int)_detectedMarkerIds.get(i, 0)[0];
                if (!_boardObjectPointsById.TryGetValue(id, out Point3[] corners3))
                    continue;

                using (Mat corner_4x1 = _detectedMarkerCorners[i].reshape(2, 4))
                using (MatOfPoint2f imagePoints = new MatOfPoint2f(corner_4x1))
                {
                    Point[] img4 = imagePoints.toArray();
                    int n = Mathf.Min(img4.Length, corners3.Length);
                    for (int k = 0; k < n; k++)
                    {
                        objPts.Add(corners3[k]);
                        imgPts.Add(img4[k]);
                    }
                }
                used++;
            }

            if (used < Mathf.Max(1, minMarkers) || objPts.Count < 4)
                return 0;

            using (MatOfPoint3f objPointsMat = new MatOfPoint3f(objPts.ToArray()))
            using (MatOfPoint2f imgPointsMat = new MatOfPoint2f(imgPts.ToArray()))
            using (Mat rotationVec = new Mat(1, 1, CvType.CV_64FC3))
            using (Mat translationVec = new Mat(1, 1, CvType.CV_64FC3))
            {
                bool ok = Calib3d.solvePnP(objPointsMat, imgPointsMat,
                    _cameraIntrinsicMatrix, _cameraDistortionCoeffs, rotationVec, translationVec);
                if (!ok)
                    return 0;

                // Mean reprojection error of the fused solve — used by the caller to gate a clean
                // lock and to reject a misdetected / false marker poisoning the pose.
                using (MatOfPoint2f projected = new MatOfPoint2f())
                {
                    Calib3d.projectPoints(objPointsMat, rotationVec, translationVec,
                        _cameraIntrinsicMatrix, _cameraDistortionCoeffs, projected);
                    Point[] pj = projected.toArray();
                    int n = Mathf.Min(pj.Length, imgPts.Count);
                    if (n > 0)
                    {
                        double sum = 0;
                        for (int k = 0; k < n; k++)
                        {
                            double dx = pj[k].x - imgPts[k].x;
                            double dy = pj[k].y - imgPts[k].y;
                            sum += Math.Sqrt(dx * dx + dy * dy);
                        }
                        reprojError = (float)(sum / n);
                    }
                }

                double[] rvecArr = new double[3];
                rotationVec.get(0, 0, rvecArr);
                double[] tvecArr = new double[3];
                translationVec.get(0, 0, tvecArr);
                PoseData poseData = ARUtils.ConvertRvecTvecToPoseData(rvecArr, tvecArr);

                // Smooth the single fused pose (its own filter slot, independent of any marker id).
                if (!_prevPoseDataDictionary.TryGetValue(BoardPoseFilterKey, out PoseData prevPose))
                {
                    prevPose = new PoseData();
                    _prevPoseDataDictionary[BoardPoseFilterKey] = prevPose;
                }
                if (prevPose.Pos != Vector3.zero)
                {
                    float t = _poseFilterCoefficient;
                    poseData.Pos = Vector3.Lerp(poseData.Pos, prevPose.Pos, t);
                    poseData.Rot = Quaternion.Slerp(poseData.Rot, prevPose.Rot, t);
                }
                _prevPoseDataDictionary[BoardPoseFilterKey] = poseData;

                // The fused board pose, expressed once in WORLD space, then applied to every pair below.
                boardWorld = camTransform.localToWorldMatrix * ARUtils.ConvertPoseDataToMatrix(ref poseData, true);

                if (pairs != null)
                {
                    foreach (var pair in pairs)
                    {
                        if (pair == null || pair.gameObject == null)
                            continue;
                        ApplyWorldPoseToTarget(boardWorld, pair);
                    }
                }
            }

            return used;
        }

        /// <summary>
        /// Writes a pose (world space) into the pair's GameObject, then applies the per-pair
        /// position/rotation/scale offsets in the posed (marker / board) frame. Shared by the
        /// single-marker and multi-marker paths.
        /// </summary>
        private void ApplyPoseToTarget(ref PoseData poseData, Transform camTransform,
                                       ArUcoTrackingAppCoordinator.MarkerGameObjectPair pair)
        {
            // Lift the camera-relative pose into world space, then defer to the shared world applier.
            Matrix4x4 boardWorld = camTransform.localToWorldMatrix * ARUtils.ConvertPoseDataToMatrix(ref poseData, true);
            ApplyWorldPoseToTarget(boardWorld, pair);
        }

        /// <summary>
        /// Writes a WORLD-space board/marker pose into the pair's GameObject, then applies the per-pair
        /// position/rotation/scale offsets in the posed frame. Shared by the single-marker path, the
        /// live fused-board path, and the frozen (locked) board path.
        /// </summary>
        private void ApplyWorldPoseToTarget(Matrix4x4 boardWorld,
                                            ArUcoTrackingAppCoordinator.MarkerGameObjectPair pair)
        {
            Transform target = pair.gameObject.transform;

            // boardWorld is a WORLD-space pose. SetTransformFromMatrix writes into
            // localPosition/localRotation/localScale, so if the target has a parent whose
            // transform isn't identity the world pose would be misinterpreted as local and the
            // model gets displaced by the parent's transform. Express the pose in the parent's
            // local frame first so the local write is correct regardless of hierarchy depth.
            Matrix4x4 m = boardWorld;
            if (target.parent != null)
                m = target.parent.worldToLocalMatrix * m;
            ARUtils.SetTransformFromMatrix(target, ref m);

            // Per-pair offsets on top of the pose. Atomic with the pose write — no drift on
            // dropped frames since it only runs when the pose is updated. The position offset
            // uses the pose rotation (applied before the rotation offset) so its axes match the
            // marker/board, not the post-offset frame.
            var poseRotation = target.localRotation;
            target.localPosition += poseRotation * pair.positionOffset;
            // Apply the rotation offset as X→Y→Z extrinsic AngleAxis (X innermost) rather than Quaternion.Euler:
            // Unity's Euler order makes X the MIDDLE axis, so at the car's X=90 flat-lay the Y and Z fields
            // gimbal-lock onto the SAME world axis ("Y and Z rotate around one axis"). This order keeps (90,0,0)
            // bit-identical but decouples Y and Z around X=90 (the lock instead sits at Y=90, which isn't used).
            Vector3 e = pair.rotationOffsetEuler;
            Quaternion rotOffset = Quaternion.AngleAxis(e.z, Vector3.forward)
                                 * Quaternion.AngleAxis(e.y, Vector3.up)
                                 * Quaternion.AngleAxis(e.x, Vector3.right);
            target.localRotation = poseRotation * rotOffset;
            target.localScale = pair.scale;
        }

        /// <summary>
        /// Explicitly release resources when the object is disposed
        /// </summary>
        public void Dispose()
        {
            ReleaseResources();
        }

        /// <summary>
        /// Clean up when object is destroyed
        /// </summary>
        void OnDestroy()
        {
            ReleaseResources();
        }

        /// <summary>
        /// Type of ArUco marker to detect
        /// </summary>
        public enum MarkerType
        {
            CanonicalMarker,
            GridBoard,
            ChArUcoBoard,
            ChArUcoDiamondMarker
        }

        /// <summary>
        /// Available ArUco dictionaries for marker detection
        /// </summary>
        public enum ArUcoDictionary
        {
            DICT_4X4_50 = Objdetect.DICT_4X4_50,
            DICT_4X4_100 = Objdetect.DICT_4X4_100,
            DICT_4X4_250 = Objdetect.DICT_4X4_250,
            DICT_4X4_1000 = Objdetect.DICT_4X4_1000,
            DICT_5X5_50 = Objdetect.DICT_5X5_50,
            DICT_5X5_100 = Objdetect.DICT_5X5_100,
            DICT_5X5_250 = Objdetect.DICT_5X5_250,
            DICT_5X5_1000 = Objdetect.DICT_5X5_1000,
            DICT_6X6_50 = Objdetect.DICT_6X6_50,
            DICT_6X6_100 = Objdetect.DICT_6X6_100,
            DICT_6X6_250 = Objdetect.DICT_6X6_250,
            DICT_6X6_1000 = Objdetect.DICT_6X6_1000,
            DICT_7X7_50 = Objdetect.DICT_7X7_50,
            DICT_7X7_100 = Objdetect.DICT_7X7_100,
            DICT_7X7_250 = Objdetect.DICT_7X7_250,
            DICT_7X7_1000 = Objdetect.DICT_7X7_1000,
            DICT_ARUCO_ORIGINAL = Objdetect.DICT_ARUCO_ORIGINAL,
        }
    }
}