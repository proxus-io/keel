// Fixtures: /api/meta entities as served to the Administrator role (captured from the sample host).
import type { EntityMeta } from '../src/api/types'

export const product: EntityMeta = {
  "id": "Inventory.Product",
  "name": "Product",
  "module": "Inventory",
  "caption": "Product",
  "kind": "entity",
  "key": "Id",
  "display": "Name",
  "navigationGroup": "Default",
  "operations": {
    "read": true,
    "write": true,
    "create": true,
    "delete": true,
    "navigate": true,
    "import": true
  },
  "members": [
    {
      "id": "Inventory.Product.Id",
      "name": "Id",
      "dataType": "guid",
      "caption": "Id",
      "order": 0,
      "required": false,
      "nullable": false,
      "isKey": true,
      "readOnly": true,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Name",
      "name": "Name",
      "dataType": "string",
      "caption": "Name",
      "order": 1,
      "required": true,
      "nullable": false,
      "maxLength": 200,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Sku",
      "name": "Sku",
      "dataType": "string",
      "caption": "Sku",
      "order": 2,
      "required": true,
      "nullable": false,
      "maxLength": 40,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Price",
      "name": "Price",
      "dataType": "decimal",
      "caption": "Price",
      "order": 3,
      "required": false,
      "nullable": false,
      "precision": 18,
      "scale": 4,
      "rangeMin": 0,
      "rangeMax": 1000000,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Cost",
      "name": "Cost",
      "dataType": "decimal",
      "caption": "Cost",
      "order": 4,
      "required": false,
      "nullable": false,
      "precision": 18,
      "scale": 4,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Stock",
      "name": "Stock",
      "dataType": "int32",
      "caption": "Stock",
      "order": 5,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Status",
      "name": "Status",
      "dataType": "enum",
      "caption": "Status",
      "order": 6,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "enumValues": [
        {
          "name": "Draft",
          "value": 0,
          "caption": "Draft"
        },
        {
          "name": "Active",
          "value": 1,
          "caption": "Active"
        },
        {
          "name": "Discontinued",
          "value": 2,
          "caption": "Discontinued"
        }
      ],
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.CategoryId",
      "name": "CategoryId",
      "dataType": "guid",
      "caption": "Category",
      "order": 7,
      "required": false,
      "nullable": true,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "reference": "Inventory.Category",
      "lookupPath": "Category.Name",
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.OwnerId",
      "name": "OwnerId",
      "dataType": "guid",
      "caption": "Owner",
      "order": 8,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.ReleasedOn",
      "name": "ReleasedOn",
      "dataType": "date",
      "caption": "Released On",
      "order": 9,
      "required": false,
      "nullable": true,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.Attributes",
      "name": "Attributes",
      "dataType": "json",
      "caption": "Attributes",
      "order": 10,
      "required": false,
      "nullable": true,
      "filterable": false,
      "sortable": false,
      "groupable": false,
      "canRead": true,
      "canWrite": true,
      "canCreate": true
    },
    {
      "id": "Inventory.Product.UpdatedAt",
      "name": "UpdatedAt",
      "dataType": "dateTime",
      "caption": "Updated At",
      "order": 11,
      "required": false,
      "nullable": false,
      "readOnly": true,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": false
    }
  ],
  "listView": {
    "id": "Inventory.Product.ListView",
    "columns": [
      "Name",
      "Sku",
      "Price",
      "Cost",
      "Stock",
      "Status",
      "Category.Name",
      "OwnerId",
      "ReleasedOn",
      "Attributes",
      "UpdatedAt"
    ]
  },
  "detailView": {
    "id": "Inventory.Product.DetailView",
    "items": [
      "Inventory.Product.Name",
      "Inventory.Product.Sku",
      "Inventory.Product.Price",
      "Inventory.Product.Cost",
      "Inventory.Product.Stock",
      "Inventory.Product.Status",
      "Inventory.Product.CategoryId",
      "Inventory.Product.OwnerId",
      "Inventory.Product.ReleasedOn",
      "Inventory.Product.Attributes",
      "Inventory.Product.UpdatedAt"
    ]
  }
}

export const sensorReading: EntityMeta = {
  "id": "Telemetry.SensorReading",
  "name": "SensorReading",
  "module": "Telemetry",
  "caption": "Sensor Reading",
  "kind": "telemetry",
  "key": null,
  "display": "Timestamp",
  "navigationGroup": "Telemetry",
  "time": "Timestamp",
  "orderBy": [
    "DeviceId",
    "Metric",
    "Timestamp"
  ],
  "operations": {
    "read": true,
    "write": false,
    "create": true,
    "delete": false,
    "navigate": true
  },
  "members": [
    {
      "id": "Telemetry.SensorReading.DeviceId",
      "name": "DeviceId",
      "dataType": "guid",
      "caption": "Device Id",
      "order": 0,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": false
    },
    {
      "id": "Telemetry.SensorReading.Metric",
      "name": "Metric",
      "dataType": "string",
      "caption": "Metric",
      "order": 1,
      "required": true,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": false
    },
    {
      "id": "Telemetry.SensorReading.Value",
      "name": "Value",
      "dataType": "double",
      "caption": "Value",
      "order": 2,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": false
    },
    {
      "id": "Telemetry.SensorReading.Quality",
      "name": "Quality",
      "dataType": "int32",
      "caption": "Quality",
      "order": 3,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": false
    },
    {
      "id": "Telemetry.SensorReading.Timestamp",
      "name": "Timestamp",
      "dataType": "dateTime",
      "caption": "Timestamp",
      "order": 4,
      "required": false,
      "nullable": false,
      "filterable": true,
      "sortable": true,
      "groupable": true,
      "canRead": true,
      "canWrite": false,
      "canCreate": false
    }
  ],
  "listView": {
    "id": "Telemetry.SensorReading.ListView",
    "columns": [
      "DeviceId",
      "Metric",
      "Value",
      "Quality",
      "Timestamp"
    ]
  },
  "detailView": {
    "id": "Telemetry.SensorReading.DetailView",
    "items": [
      "Telemetry.SensorReading.DeviceId",
      "Telemetry.SensorReading.Metric",
      "Telemetry.SensorReading.Value",
      "Telemetry.SensorReading.Quality",
      "Telemetry.SensorReading.Timestamp"
    ]
  }
}
