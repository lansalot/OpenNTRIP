window.casterMap = {
  map: null,
  layer: null,

  init: function (elementId) {
    if (this.map) {
      return;
    }

    this.map = L.map(elementId).setView([20, 0], 2);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 19,
      attribution: '&copy; OpenStreetMap contributors'
    }).addTo(this.map);
    this.layer = L.layerGroup().addTo(this.map);
  },

  render: function (markers) {
    if (!this.map || !this.layer) {
      return;
    }

    this.layer.clearLayers();
    for (const marker of markers) {
      const color = marker.role === 'Base' ? '#16a34a' : '#2563eb';
      L.circleMarker([marker.latitude, marker.longitude], {
        radius: 8,
        color: color,
        fillColor: color,
        fillOpacity: 0.85
      })
        .bindTooltip(marker.label)
        .bindPopup(marker.label)
        .addTo(this.layer);
    }
  }
};
