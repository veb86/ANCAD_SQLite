-- Columns come from the BobrovXDATA Repeat parameter Spec.
CREATE VIEW Spec_Summary AS
SELECT Spec_Pos, Spec_Name, SUM(Spec_Count) AS Total_Count
FROM Repeat_Spec
GROUP BY Spec_Pos, Spec_Name;
