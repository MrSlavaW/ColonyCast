#!/bin/bash
set -e
sudo systemctl stop colonyserver colonyserver-dev || true
sudo tar xzf /tmp/colony-update.tar.gz -C /opt/colonyserver
sudo tar xzf /tmp/colony-update.tar.gz -C /opt/colonyserver-dev
sudo chown -R ubuntu:ubuntu /opt/colonyserver /opt/colonyserver-dev
chmod +x /opt/colonyserver/ColonyCast.Server /opt/colonyserver-dev/ColonyCast.Server
sudo systemctl start colonyserver colonyserver-dev
sleep 4
systemctl is-active colonyserver colonyserver-dev
curl -s -m 5 http://127.0.0.1:18080/health
echo
curl -s -m 5 http://127.0.0.1:18081/health
echo
rm -f /tmp/colony-update.tar.gz /tmp/deploy-both.sh
