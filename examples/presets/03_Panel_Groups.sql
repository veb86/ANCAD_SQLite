-- Count devices per panel and system, keeping panels without devices.
CREATE VIEW Panel_Groups AS
SELECT panel.Device_Id, panel.Name AS Panel_Name, entity.SystemType,
       COUNT(device.Device_Id) AS Device_Count
FROM Panels AS panel
LEFT JOIN Devices AS device ON device.Panel_Device_Id = panel.Device_Id COLLATE NOCASE
LEFT JOIN AllEntities AS entity ON entity.Device_Id = device.Device_Id
GROUP BY panel.Device_Id, panel.Name, entity.SystemType;
