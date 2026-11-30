using UnityEngine;
using TownsPeople.MotionMatching; // Gives access to MotionFeatureLayout

public class MMLayoutTest : MonoBehaviour
{
    private void Start()
    {
        // Total floats in one feature vector with 3 trajectory points
        Debug.Log("Dimension: " + MotionFeatureLayout.Dimension(3));
        // Index 0 should belong to the foot position group (id 0)
        Debug.Log("Group of 0: " + MotionFeatureLayout.GroupOf(0, 3));
        // Last index should belong to the trajectory direction group (id 4)
        Debug.Log("Group of 26: " + MotionFeatureLayout.GroupOf(26, 3));
    }
}