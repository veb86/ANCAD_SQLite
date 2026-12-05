-- Join each cable to the drawing objects at both ends.
CREATE VIEW Cable_Journal AS
SELECT cable.Device_Id, entity.Handle, cable.Mark, cable.Length,
       source.Handle AS Start_Handle, source.BlockName AS Start_Block,
       destination.Handle AS End_Handle, destination.BlockName AS End_Block
FROM Cables AS cable
JOIN AllEntities AS entity ON entity.Device_Id = cable.Device_Id
LEFT JOIN AllEntities AS source ON source.Device_Id = cable.Start_Device_Id COLLATE NOCASE
LEFT JOIN AllEntities AS destination ON destination.Device_Id = cable.End_Device_Id COLLATE NOCASE;
