window.casterMap = {
  map: null,
  layer: null,
  element: null,

  init: function (elementId) {
    const element = document.getElementById(elementId);
    if (!element) {
      return;
    }

    // Keep the live map only while it is still attached to the same container.
    // After client-side navigation the page renders a new container element.
    if (this.map && this.element === element && element.isConnected) {
      this.map.invalidateSize();
      return;
    }

    this.destroy();

    this.element = element;
    this.map = L.map(element).setView([20, 0], 2);
    L.tileLayer('https://tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 19,
      attribution: '&copy; OpenStreetMap contributors'
    }).addTo(this.map);
    this.layer = L.layerGroup().addTo(this.map);
  },

  destroy: function () {
    if (this.map) {
      this.map.remove();
    }

    this.map = null;
    this.layer = null;
    this.element = null;
  },

  render: function (markers) {
    if (!this.map || !this.layer) {
      return;
    }

    this.layer.clearLayers();
    for (const marker of markers) {
      const color = marker.role === 'Base' ? '#2563eb' : '#16a34a';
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
